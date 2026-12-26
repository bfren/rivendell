#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Deploy check: run both ends of the tunnel from the files in deploy/, with a pretend provider, and test them.

.DESCRIPTION
    The remote machine and home are each a container that runs Docker, so the compose files run as they would on two
    machines.
    Passes only if:
      - the setup image makes files that work, and finds a key that is in the wrong place;
      - './rv check' says when it couldn't look at something, and not that it is wrong;
      - './rv upgrade' keeps the settings, also of files that 0.2.0 made, backs up, and changes nothing if it can't work;
      - './rv backup' and the daily container copy the database while the app has it open, old backups are deleted, and
        './rv restore' puts everything back with a serial that the provider takes;
      - it is quiet unless a step fails or it is told to be verbose, on both machines;
      - the relay stops if a setting is missing or wrong, or its firewall can't be loaded, but starts without alerts;
      - Caddy and bfren/caddy-proxy reach the app, which refuses a user name that a browser sent, or that anything sent
        without the proxy's secret;
      - bfren/caddy-proxy lets nobody else read the secret's file after it regenerates;
      - a zone added only through the app, with a key that the app made, is copied by a provider, which is told of a
        change;
      - the zone's settings say why the provider was refused, until it copies the zone;
      - the app sees that both home and the provider are up to date;
      - nobody else gets an answer, and a provider without the key gets no zone;
      - the tunnel reaches nothing at home but BIND;
      - home is told its own address, which the app asks for, and nobody else can;
      - everything works again after WireGuard's container restarts, and after home does;
      - ntfy is told when home stops answering and when it answers again;
      - the app tells ntfy when BIND hasn't been told about a change, with the token that './rv alerts' has just set;
      - a test alert can be sent from both machines, and from the remote by the app, which says why if it can't;
      - a topic over plain http is refused by the relay, './rv alerts' and './rv check', and stops an upgrade before it
        backs up, on both machines, unless NTFY_ALLOW_HTTP allows it, which './rv check' then notes.

    Docker must be able to run privileged containers.

.EXAMPLE
    ./scripts/deploy-check.ps1
    ./scripts/deploy-check.ps1 -NoBuild -Keep   # use the images that are there, and leave the containers running

.PARAMETER AppArchive
    A file to load the app's image from, or to save it in if it isn't there. GitHub keeps it between runs, because building
    the app takes the longest. Whoever gives it must make sure that nothing in the image has changed.
#>
param([switch] $Keep, [switch] $NoBuild, [string] $AppArchive)

$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

# On Windows without Docker Desktop, use the Docker engine in the default WSL distribution.
if (-not (Get-Command docker -ErrorAction SilentlyContinue) -and (Get-Command wsl -ErrorAction SilentlyContinue)) {
    function docker { $input | wsl --exec docker @args } # --exec, so that no shell reads the arguments
    $dockerCommand = 'wsl', '--exec', 'docker'
}
else { $dockerCommand = , 'docker' }

$registry = 'quay.io/bfren'
$version = (Get-Content Version -Raw).Trim()
$relayImage = "$registry/rivendell-relay:$version"
$tunnelImage = "$registry/rivendell-tunnel:$version"
$appImage = "$registry/rivendell:$version"
$setupImage = "$registry/rivendell-setup:$version"
$bind = "$registry/bind:" + (Select-String '^BF_BIND_VERSION=(\S+)' deploy/primary/.env.example).Matches[0].Groups[1].Value # the one home will run
$proxy = 'quay.io/bfren/caddy-proxy:2.1.3' # the first to keep /sites private (#163)
$dind = 'docker:29-dind'
$remote = '198.51.100.10'
$homeIp = '198.51.100.20'
$provider = '198.51.100.53'
$stranger = '198.51.100.66'
$containers = 'check-remote', 'check-home', 'check-provider', 'check-stranger'

# On Windows, PowerShell ends what it pipes with CRLF, so the script ends with a comment for the CR to be part of.
function Format-Script([string] $Script) { $Script.ReplaceLineEndings("`n") + "`n#" }

# Run Docker commands at the same time, each under a name, and return what each wrote and whether it worked. They mostly
# wait, so this takes about as long as the slowest (#92).
function Invoke-Docker([Collections.Specialized.OrderedDictionary] $Commands) {
    $results = @{}
    $Commands.GetEnumerator() | ForEach-Object -ThrottleLimit 12 -Parallel {
        $program, $arguments = @($using:dockerCommand) + $_.Value
        $output = (& $program @arguments 2>&1) -join "`n"
        @{ Name = $_.Key; Output = $output; Ok = $LASTEXITCODE -eq 0 }
    } | ForEach-Object { $results[$_.Name] = $_ }
    $results
}

# Run a script in a container, and return what it writes. Fails if the script does.
# The shell reads the script from its input, so a command that reads its own needs < /dev/null, or it takes the rest.
function Invoke-In([string] $Container, [string] $Script) {
    $output = Format-Script $Script | docker exec -i $Container sh -e 2>&1
    $text = $output -join "`n"
    if ($LASTEXITCODE -ne 0) { Write-Host $text; throw "A step failed in $Container." } # the script may hold keys
    $text
}

# Run a script in a container until what it writes matches.
function Wait-For([string] $What, [string] $Container, [string] $Script, [string] $Pattern, [int] $Seconds = 90) {
    $end = (Get-Date).AddSeconds($Seconds)
    do {
        $output = (Format-Script $Script | docker exec -i $Container sh 2>&1) -join "`n"
        if ($output -match $Pattern) { Write-Host "ok: $What"; return }
        Start-Sleep -Seconds 1
    } while ((Get-Date) -lt $end)
    Write-Host $output
    throw "$What - not within $Seconds s."
}

function Assert-That([string] $What, [bool] $Ok, [string] $Detail = '') {
    if (-not $Ok) { Write-Host $Detail; throw "$What - failed." }
    Write-Host "ok: $What"
}

function Remove-All {
    docker rm --force --volumes @containers *> $null
    docker network rm rivendell-check *> $null
}

if (-not $NoBuild) {
    Write-Host '== Images' -ForegroundColor Cyan
    $cached = $AppArchive -and (Test-Path $AppArchive)
    $commands = [ordered]@{
        'the relay image is built' = 'build', '-t', $relayImage, '--target', 'relay', '-f', 'deploy/relay/Dockerfile', '.'
        'the tunnel image is built' = 'build', '-t', $tunnelImage, '--target', 'tunnel', '-f', 'deploy/relay/Dockerfile', '.'
        'the setup image is built' = 'build', '-t', $setupImage, '-f', 'deploy/setup/Dockerfile', '.'
    }
    if ($cached) { $commands['the app image is loaded, as nothing in it has changed'] = 'load', '-i', $AppArchive }
    else { $commands['the app image is built'] = 'build', '-t', $appImage, '.' }
    foreach ($image in $bind, $proxy, $dind, 'caddy:2') { $commands["$image is pulled"] = 'pull', '--quiet', $image }
    $results = Invoke-Docker $commands
    foreach ($what in $commands.Keys) { Assert-That $what $results[$what].Ok $results[$what].Output }
    if ($AppArchive -and -not $cached) {
        docker save -o $AppArchive $appImage
        if ($LASTEXITCODE -ne 0) { throw 'The app image could not be saved.' }
    }
}

Write-Host '== Settings that the relay must refuse' -ForegroundColor Cyan
$good = @{
    SECONDARIES = $provider; HOME_TUNNEL_IP = '10.18.7.2'; HOME_PORT = '5353'
    NTFY_URL = 'http://ntfy.invalid'; NTFY_TOKEN = 'token'; NTFY_ALLOW_HTTP = 'true'
}
$bad = @(
    @{ SECONDARIES = '' }, @{ SECONDARIES = 'ns1.example.net' }, @{ SECONDARIES = "$provider,192.0.2.0/24" },
    @{ SECONDARIES = '192.0.2.256' }, @{ SECONDARIES = "$provider," }, @{ HOME_TUNNEL_IP = '10.18.7' },
    @{ HOME_PORT = '0' }, @{ HOME_PORT = '65536' }, @{ HOME_PORT = 'domain' },
    @{ NTFY_URL = '' }, @{ NTFY_TOKEN = '' },
    # the topic is plain http, which sends the token unencrypted, so only 'true' allows it (#153)
    @{ NTFY_ALLOW_HTTP = '' }, @{ NTFY_ALLOW_HTTP = 'false' }, @{ NTFY_ALLOW_HTTP = '1' }, @{ NTFY_ALLOW_HTTP = 'True' },
    @{ NTFY_URL = 'ntfy.invalid/topic' }, @{ NTFY_URL = 'file:///topic' }
)
$commands = [ordered]@{}
foreach ($change in $bad) {
    $settings = $good.Clone()
    foreach ($key in $change.Keys) { $settings[$key] = $change[$key] }
    $run = $settings.GetEnumerator() | ForEach-Object { '-e', "$($_.Key)=$($_.Value)" }
    $key = @($change.Keys)[0]
    $commands["refuses $key '$($change[$key])'"] = @('run', '--rm', '--cap-drop', 'ALL', '--cap-add', 'NET_ADMIN') + $run + $relayImage
}
$refusals = @($commands.Keys)
$noFirewall = 'stops before the tunnel if the firewall is not loaded'
$run = $good.GetEnumerator() | ForEach-Object { '-e', "$($_.Key)=$($_.Value)" }
$commands[$noFirewall] = @('run', '--rm', '--cap-drop', 'ALL') + $run + $relayImage
$noAlerts = 'starts with nowhere to send alerts'
$run = $good.GetEnumerator() | ForEach-Object { '-e', "$($_.Key)=$($_.Key -like 'NTFY_*' ? '' : $_.Value)" }
$commands[$noAlerts] = @('run', '--rm', '--cap-drop', 'ALL', '--cap-add', 'NET_ADMIN') + $run + $relayImage
$httpsOnly = 'starts with an https topic in any case, and plain http not allowed'
$run = $good.GetEnumerator() | ForEach-Object {
    '-e', "$($_.Key)=$(@{ NTFY_URL = 'HTTPS://ntfy.invalid'; NTFY_ALLOW_HTTP = 'false' }[$_.Key] ?? $_.Value)"
}
$commands[$httpsOnly] = @('run', '--rm', '--cap-drop', 'ALL', '--cap-add', 'NET_ADMIN') + $run + $relayImage
# the relay never gets this far with such a topic, but the token must not depend on that alone
$noSend = 'sends nothing to a plain http topic that is not allowed'
$commands[$noSend] = @('run', '--rm', '--entrypoint', '/etc/rivendell/test-alert', '-e', 'NTFY_URL=http://ntfy.invalid',
    '-e', 'NTFY_TOKEN=token', $relayImage)
$results = Invoke-Docker $commands
foreach ($what in $refusals) {
    # it has no tunnel configuration, so it stops in any case: what matters is that it got no further than this
    $log = $results[$what].Output
    Assert-That $what ($log -match 'Terminating container' -and $log -notmatch 'Loading the firewall') $log
}
$log = $results[$noFirewall].Output
Assert-That $noFirewall `
    ($log -match 'Loading the firewall' -and $log -match 'Terminating container' -and $log -notmatch 'Starting the tunnel') $log

$log = $results[$noAlerts].Output
Assert-That $noAlerts ($log -match 'Loading the firewall') $log
$log = $results[$httpsOnly].Output
Assert-That $httpsOnly ($log -match 'Loading the firewall') $log
$log = $results[$noSend].Output
Assert-That $noSend ($log -match '^NTFY_URL must be an https address' -and $log -notmatch 'could not be reached') $log

Write-Host '== Start' -ForegroundColor Cyan
Remove-All
try {
    docker network create --subnet 198.51.100.0/24 rivendell-check | Out-Null
    docker run -d --privileged --name check-remote --network rivendell-check --ip $remote $dind | Out-Null
    docker run -d --privileged --name check-home --network rivendell-check --ip $homeIp -p 127.0.0.1::80 $dind | Out-Null
    foreach ($name in 'provider', 'stranger') {
        docker run -d --name "check-$name" --network rivendell-check --ip (Get-Variable $name -ValueOnly) `
            --entrypoint sleep $bind infinity | Out-Null
    }
    if ($LASTEXITCODE -ne 0) { throw 'The containers could not be started.' }

    foreach ($name in 'remote', 'home') {
        Wait-For "Docker runs on $name" "check-$name" 'docker ps --quiet && echo up' '^up'
        docker exec "check-$name" mkdir -p /data/rivendell
    }
    $images = @{ remote = "$relayImage $setupImage"
        home = "$tunnelImage $appImage $setupImage $bind caddy:2 $proxy" }
    $commands = [ordered]@{}
    foreach ($name in $images.Keys) {
        $commands["$name has the images"] = 'run', '--rm', '-v', '/var/run/docker.sock:/var/run/docker.sock', '--entrypoint', 'sh', $dind,
            '-c', "docker save $($images[$name]) | docker exec -i check-$name docker load"
    }
    $results = Invoke-Docker $commands
    foreach ($what in $commands.Keys) { Assert-That $what $results[$what].Ok $results[$what].Output }

    # the steps in deploy/README.md, with the pretend provider in place of Hetzner
    $setup = "docker run --rm --network host -v /data/rivendell:/rivendell $setupImage"
    # with nobody to ask, each makes its own key and then stops, as if the other machine's isn't known yet
    $key = { param($name, $command) [regex]::Match((Invoke-In "check-$name" "$setup $command 2>&1 || true"), 'public key.*?:\s+(\S{44})').Groups[1].Value }
    $homeKey = & $key 'home' 'home'
    $relayKey = & $key 'remote' 'remote'
    # the pretend ntfy is plain http, which each machine must be told to allow (#153)
    foreach ($name in 'home', 'remote') {
        $told = Invoke-In "check-$name" @"
$setup alerts --ntfy-url http://$provider/cgi-bin/ntfy --ntfy-token check-token 2>&1 || echo refused
grep '^NTFY_' /data/rivendell/.env
sed -i 's/^NTFY_ALLOW_HTTP=.*/NTFY_ALLOW_HTTP=true/' /data/rivendell/.env
"@
        Assert-That "$name takes no topic over plain http until that is allowed" `
            ($told -match 'is not right for: The ntfy topic' -and $told -match 'refused' -and $told -match '(?m)^NTFY_URL=$' -and
            $told -match '(?m)^NTFY_ALLOW_HTTP=false$') $told
    }
    Invoke-In 'check-home' @"
$setup home --remote-key $relayKey --remote-ip $remote \
    --ntfy-url http://$provider/cgi-bin/ntfy --ntfy-token check-token
cd /data/rivendell
docker compose up -d --no-build --wait

# what the proxies must send, which 'home' made
secret=`$(sed -n 's/^PROXY_SECRET=//p' .env)

# Caddy itself, with Authentik on port 80 and a password on port 81, and a pretend Authentik that lets a browser in if it has the right cookie
example="docker run --rm --entrypoint cat $setupImage /setup/proxy"
`$example/Caddyfile-authentik | sed -e 's|^rivendell.example.com|:80|' -e "s|<secret>|`$secret|" > /Caddyfile
hash=`$(docker run --rm caddy:2 caddy hash-password --plaintext check-password)
`$example/Caddyfile | sed -e 's|^rivendell.example.com|:81|' -e "s|<hash>|`$hash|" -e "s|<secret>|`$secret|" >> /Caddyfile
cat >> /Caddyfile <<'END'
:9000 {
	@user header Cookie *check-user*
	header @user X-authentik-username check
	respond 200
}
END
docker run -d --name caddy --restart unless-stopped --network rivendell --network-alias authentik -p 80:80 -p 81:81 \
    -v /Caddyfile:/etc/caddy/Caddyfile:ro caddy:2

# bfren/caddy-proxy: as in step 5 of deploy/README.md, and with Authentik instead
mkdir -p /data/proxy/ssl /data/proxy/sites
cd /data/proxy
cat > docker-compose.yml <<'END'
services:
  proxy:
    image: $proxy
    restart: unless-stopped
    ports:
      - "443:443"
    environment:
      - BF_PROXY_DOMAIN=proxy.example.com
      - BF_PROXY_USE_INTERNAL_CA=1
    volumes:
      - ./ssl:/ssl
      - ./sites:/sites
    networks:
      - rivendell
networks:
  rivendell:
    external: true
END
for name in rivendell authentik; do
    echo "127.0.0.1 `$name.example.com" >> /etc/hosts
    install -d -o 1000 -g 1000 sites/`$name.example.com.d
    `$example/caddy-proxy-secret.json | sed "s|<secret>|`$secret|" > sites/`$name.example.com.d/20-secret.json
    chown 1000:1000 sites/`$name.example.com.d/20-secret.json
    chmod 600 sites/`$name.example.com.d/20-secret.json
done
`$example/caddy-proxy-authentik.json > sites/authentik.example.com.d/10-authentik.json
docker compose up -d --wait
docker compose exec -T proxy proxy-adduser me check-password < /dev/null
cat > ssl/conf.json <<'END'
{ "domains": [
  { "primary": "rivendell.example.com", "upstream": "http://rivendell:8080", "auth": ["me"],
    "userHeader": "X-Authentik-Username" },
  { "primary": "authentik.example.com", "upstream": "http://rivendell:8080" }
] }
END
docker compose exec -T proxy proxy-regenerate < /dev/null
"@ | Out-Null
    Invoke-In 'check-remote' @"
$setup remote --home-key $homeKey \
    --ntfy-url http://$provider/cgi-bin/ntfy --ntfy-token check-token
$setup provider $provider
cd /data/rivendell
echo CHECK_EVERY=3sec >> .env
docker compose up -d --no-build --wait
"@ | Out-Null

    Write-Host '== The app, through Caddy' -ForegroundColor Cyan
    $base = 'http://' + (docker port check-home 80/tcp | Select-Object -First 1)
    $user = @{ Cookie = 'check-user=1' }
    Wait-For 'Caddy runs' 'check-home' 'wget -qO- http://127.0.0.1/healthz 2>&1; wget -S -qO- http://127.0.0.1/ 2>&1' '401'
    $forged = Invoke-WebRequest "$base/" -Headers @{ 'X-authentik-username' = 'forged' } -SkipHttpErrorCheck
    Assert-That "a browser can't choose its user name" ($forged.StatusCode -eq 401) $forged.StatusCode
    # anything on the proxy's network, or on the host, can reach the app itself (#150)
    $direct = "docker exec caddy wget -S -qO- http://rivendell:8080/ 2>&1 --header 'X-Authentik-Username: forged'"
    $forged = Invoke-In 'check-home' "$direct || true"
    Assert-That "nor can anything else that reaches the app, without the proxy's secret" ($forged -match ' 401 ' -and $forged -notmatch ' 200 ') $forged
    $known = Invoke-In 'check-home' "$direct --header ""X-Rivendell-Secret: `$(sed -n 's/^PROXY_SECRET=//p' /data/rivendell/.env)"""
    Assert-That 'which is all that it lacked' ($known -match ' 200 ') $known

    # each way to log in: the right user gets in, and a user name that a browser sends is never believed
    $basic = 'Authorization: Basic ' + [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes('me:check-password'))
    $logins = [ordered]@{
        'bfren/caddy-proxy with a password' = 'https://rivendell.example.com/', $basic
        'bfren/caddy-proxy with Authentik' = 'https://authentik.example.com/', 'Cookie: check-user=1'
        'Caddy with a password' = 'http://127.0.0.1:81/', $basic
    }
    foreach ($login in $logins.Keys) {
        $url, $header = $logins[$login]
        $get = "wget --no-check-certificate -S -qO- $url 2>&1 --header"
        Wait-For "$login lets the right user in" 'check-home' "$get '$header'" ' 200 '
        $forged = Invoke-In 'check-home' "$get 'X-Authentik-Username: forged' || true"
        Assert-That "$login refuses a user name from a browser" ($forged -match ' 401 ' -and $forged -notmatch ' 200 ') $forged
    }
    # before 2.1.3, a regenerate let everyone on the proxy's machine read the secret (#163)
    $modes = Invoke-In 'check-home' 'cd /data/proxy/sites && stat -c "%a %n" . rivendell.example.com.d rivendell.example.com.d/20-secret.json'
    Assert-That "the proxy keeps its secret's file private when it regenerates" `
        ($modes -match '(?m)^700 \.$' -and $modes -match '(?m)^700 rivendell\.example\.com\.d$' -and $modes -match '(?m)^600 .*/20-secret\.json$') $modes
    # the literal text of Caddy's placeholder would be sent as the user name, and let anyone in
    $mistake = Invoke-In 'check-home' @"
cd /data/proxy
cp -p ssl/conf.json /tmp/conf.json
sed -i 's|"auth": \["me"\],||' ssl/conf.json
docker compose exec -T proxy proxy-regenerate 2>&1 < /dev/null || echo refused
cp -p /tmp/conf.json ssl/conf.json
"@
    Assert-That 'the proxy refuses to pass on a user without a password' `
        ($mistake -match 'userHeader requires auth' -and $mistake -match 'refused') $mistake

    $elsewhere = Invoke-WebRequest "$base/providers/new" -Method Post -Body @{ name = 'x' } -Headers ($user + @{ 'Sec-Fetch-Site' = 'cross-site' }) -SkipHttpErrorCheck
    Assert-That "another site can't send a form" ($elsewhere.StatusCode -eq 403) $elsewhere.StatusCode
    function Send-Form([string] $Path, [hashtable] $Form) {
        (Invoke-WebRequest "$base$Path" -Method Post -Body $Form -Headers $user -SkipHttpErrorCheck).Content
    }
    function Get-ZoneSettings([int] $id = 1) {
        [Net.WebUtility]::HtmlDecode((Invoke-WebRequest "$base/zones/$id/settings" -Headers $user -SkipHttpErrorCheck).Content)
    }
    $saved = Send-Form '/providers/new' @{
        kind = 'Other'; name = 'Pretend'; nameservers = 'ns1.example.net'; 'ns-addresses' = $provider
        'transfer-ips' = $provider; 'notify-ips' = $provider
    }
    Assert-That 'a provider can be added' ($saved -match 'Pretend') $saved
    $saved = Send-Form '/providers/new' @{ kind = 'Hetzner' }
    Assert-That 'and so can Hetzner, with nothing to fill in' ($saved -match 'robotns2.second-ns.de') $saved
    $saved = Send-Form '/zones/new' @{ name = 'example.com'; providers = '1' }
    Assert-That 'BIND loads a new zone' ($saved -match 'example.com' -and $saved -notmatch 'BIND has not been told yet') $saved
    Assert-That 'and its page says where to set the provider up' ($saved -match 'If Pretend isn') $saved
    $paste = Get-ZoneSettings
    $keyName = [regex]::Match($paste, 'data-copy="([0-9a-f-]{36}\.example\.com)"').Groups[1].Value
    $secret = [regex]::Match($paste, 'data-copy="([A-Za-z0-9+/]{43}=)"').Groups[1].Value
    Assert-That 'and its settings show what to paste at the provider' `
        ($keyName -and $secret -and $paste -match "data-copy=""$([regex]::Escape($remote))""" -and $paste -match "rv provider $([regex]::Escape($provider))") $paste
    $modes = Invoke-In 'check-home' 'cd /data/rivendell/v && stat -c "%a %n" bind/zones.conf data/rivendell.db'
    Assert-That 'and nobody else can read the secret' ($modes -match '640 bind/zones.conf' -and $modes -match '600 data/rivendell.db') $modes

    # Hetzner sets the name of its key, which has the remote's address in it
    Send-Form '/zones/new' @{ name = 'example.org'; providers = '2' } | Out-Null
    $saved = Get-ZoneSettings 2
    Assert-That "Hetzner's key has the remote's address in its name" ($saved -match "data-copy=""example\.org\.$([regex]::Escape($remote))""") $saved

    # what someone would run when it doesn't work, for each of the mistakes that it must explain (#65)
    $check = 'cd /data/rivendell; ./rv check 2>&1 || true'
    $lost = Invoke-In 'check-home' "cd /data/rivendell; cp -p v/keys/rndc.key copy.key; $check; rm copy.key"
    Assert-That 'check warns of a key that is in the wrong place' ($lost -match 'warning: copy.key is a key outside v/keys') $lost

    # it must never report a fault because it couldn't look, or looked in the wrong place (#88)
    $blind = Invoke-In 'check-home' @'
mkdir -p /tmp/blind /tmp/empty
cat > /tmp/blind/docker <<'END'
#!/bin/sh
case " $* " in *" exec "*) echo "no such luck" >&2; exit 1 ;; esac
exec /usr/local/bin/docker "$@"
END
chmod +x /tmp/blind/docker
cd /data/rivendell
PATH=/tmp/blind:$PATH ./rv check 2>&1 || true
'@
    Assert-That "check says that it couldn't look at the tunnel, and why" `
        ($blind -match "unknown: The tunnel couldn't be checked" -and $blind -match 'no such luck') $blind
    Assert-That 'and not that it is down' ($blind -notmatch "isn't answering|Nothing has arrived") $blind
    $stopped = Invoke-In 'check-home' "cd /data/rivendell; docker compose stop app 2>&1; $check; docker compose up -d --no-build --wait 2>&1"
    Assert-That 'check finds a container that has stopped' ($stopped -match 'PROBLEM: app is exited') $stopped
    $empty = Invoke-In 'check-home' "docker run --rm -v /tmp/empty:/rivendell $setupImage upgrade 2>&1 || true; ls -A /tmp/empty | wc -l"
    Assert-That 'in the wrong folder, it says so and makes nothing' ($empty -match "aren't in this folder" -and $empty -match '(?m)^0$') $empty

    # WireGuard takes a name for the remote, and then only docker-compose.yml had its address until 0.2.0 (#69). These are
    # as 0.2.0 made them, with a .env of someone's own (#88)
    $kept = Invoke-In 'check-home' @"
cp -a /data/rivendell /data/named
sed -i 's/^\( *Endpoint *= *\)[0-9.]*:/\1remote.example.com:/' /data/named/v/wg/wg-rivendell.conf
sed -i -e 's/`${RIVENDELL_VERSION[^}]*}/0.2.0/' -e 's/`${BF_BIND_VERSION[^}]*}/1.1/' -e 's/`${REMOTE_IP[^}]*}/$remote/' /data/named/docker-compose.yml
printf 'MINE=1\nNTFY_URL=\nNTFY_TOKEN=\nRIVENDELL_VERSION=0.0.1' > /data/named/.env
docker run --rm -v /data/named:/rivendell $setupImage upgrade 2>&1
grep -h '=\|^ *Endpoint' /data/named/.env /data/named/v/wg/wg-rivendell.conf | grep -v Key
cd /data/named && docker compose config --quiet && echo 'settings are complete'
"@
    Assert-That "upgrade keeps the remote's address when the tunnel has its name" `
        ($kept -match "REMOTE_IP=$([regex]::Escape($remote))" -and $kept -match 'remote.example.com:51820') $kept
    Assert-That 'and puts the versions in .env, and leaves the rest of it alone' `
        ($kept -match 'MINE=1' -and $kept -match 'RIVENDELL_ROLE=home' -and $kept -match "RIVENDELL_VERSION=$([regex]::Escape($version))\s" -and
        $kept -notmatch '0\.0\.1' -and $kept -match 'settings are complete') $kept
    Assert-That 'and puts a new setting beside those that it belongs with' ($kept -match 'NTFY_TOKEN=\s+NTFY_ALLOW_HTTP=false') $kept
    Assert-That "and makes the proxy's secret, and says that the proxy needs it" `
        ($kept -match 'PROXY_SECRET=[0-9A-F]{64}\s' -and $kept -match 'until your proxy has its new secret') $kept
    $found = Invoke-In 'check-home' @"
sed -i 's/^\( *Endpoint *= *\).*:/\1198.51.100.99:/' /data/named/v/wg/wg-rivendell.conf
echo '// lost.example has no secret for its key lost-key' >> /data/named/v/bind/zones.conf
docker run --rm -v /data/named:/rivendell $setupImage check 2>&1 || true
docker run --rm -v /data/named:/rivendell $setupImage home 2>&1
stat -c 'mode %a' /data/named/.env
grep REMOTE_IP= /data/named/.env
sed -i '/^ *Endpoint/d' /data/named/v/wg/wg-rivendell.conf
sed -i 's|^NTFY_URL=.*|NTFY_URL=http://ntfy.invalid/x|' /data/named/.env
docker run --rm -v /data/named:/rivendell $setupImage check 2>&1 || true
echo '== plain http'
sed -i 's|^NTFY_TOKEN=.*|NTFY_TOKEN=x|' /data/named/.env
docker run --rm -v /data/named:/rivendell $setupImage check 2>&1 || true
docker run --rm -v /data/named:/rivendell $setupImage backup 2>&1 || echo 'backup refused'
ls /data/named/v/backup 2>/dev/null | grep -q . || echo 'no backups'
echo '# mine' >> /data/named/docker-compose.yml
docker run --rm -v /data/named:/rivendell $setupImage upgrade 2>&1 || echo 'upgrade refused'
tail -n 1 /data/named/docker-compose.yml
sed -i '/^# mine/d' /data/named/docker-compose.yml
echo '== allowed'
echo 'NTFY_ALLOW_HTTP="true" # by hand' >> /data/named/.env
docker run --rm -v /data/named:/rivendell $setupImage check 2>&1 || true
"@
    $found, $plain, $allowed = $found -split '== plain http|== allowed'
    # the app wouldn't start, so an upgrade must stop while the old version can still be started again (#153)
    Assert-That 'check finds a topic over plain http, and says both ways out' `
        ($plain -match 'PROBLEM: NTFY_URL in .env is not an https address' -and $plain -match './rv alerts' -and
        $plain -match 'NTFY_ALLOW_HTTP=true' -and $plain -notmatch 'ntfy.invalid') $plain
    Assert-That 'and an upgrade would stop before it backs anything up' `
        ($plain -match 'Nothing has been backed up or changed' -and $plain -match 'backup refused' -and $plain -match 'no backups') $plain
    # run by hand, 'upgrade' comes before rv's backup, and rv would then start a version that doesn't start
    Assert-That 'nor does the image replace a file when its upgrade is run by hand' `
        ($plain -match 'Nothing has been changed\.' -and $plain -match 'upgrade refused' -and $plain -match '(?m)^# mine$' -and
        $plain -notmatch 'Replaced') $plain
    Assert-That 'but not once it is allowed, even by hand, which check notes' `
        ($allowed -notmatch 'not an https address' -and $allowed -match '(?m)^note:    NTFY_ALLOW_HTTP is on') $allowed
    Assert-That 'home can be set up with nowhere to send alerts' ($found -match 'This machine will send no alerts') $found
    Assert-That 'but not with a topic and no token' ($found -match 'PROBLEM: NTFY_TOKEN in .env is empty') $found
    Assert-That 'check finds that the remote has a new address' ($found -match 'but the tunnel goes to 198.51.100.99') $found
    # the tunnel's settings are read only when wg starts, and 'up' doesn't restart it for them (#232)
    Assert-That 'and says to restart the tunnel, which takes the new address only then' `
        ($found -match 'docker compose restart wg') $found
    Assert-That 'and a zone that has lost its key' ($found -match 'lost.example has lost the secret of its key lost-key') $found
    Assert-That 'and settings with no address for the remote' ($found -match 'wg-rivendell.conf has no Endpoint') $found
    Assert-That 'and says that there are no alerts, but not as a warning' ($found -match '(?m)^note:    no alerts are set up') $found
    # 0.2.0's could be read by anyone, and now it has a token in it (#123)
    Assert-That 'and nobody else can read the settings' ($found -match 'mode 600') $found
    Assert-That 'home takes the new address' ($found -match 'REMOTE_IP=198.51.100.99') $found
    $found = Invoke-In 'check-remote' @"
cp -a /data/rivendell /data/quiet
sed -i 's/^NTFY_\([A-Z]*\)=.*/NTFY_\1=/' /data/quiet/.env
quiet="docker run --rm --network host -v /data/quiet:/rivendell $setupImage"
`$quiet remote 2>&1
`$quiet check 2>&1
sed -i 's/^NTFY_TOKEN=/NTFY_TOKEN=x/' /data/quiet/.env
`$quiet check 2>&1
echo '== plain http'
sed -i -e 's|^NTFY_URL=.*|NTFY_URL=HTTP://ntfy.invalid/x|' -e 's/^NTFY_ALLOW_HTTP=.*/NTFY_ALLOW_HTTP=1/' /data/quiet/.env
`$quiet check 2>&1
`$quiet backup 2>&1 || echo 'backup refused'
ls /data/quiet/v/backup 2>/dev/null | grep -q . || echo 'no backups'
echo '# mine' >> /data/quiet/docker-compose.yml
`$quiet upgrade 2>&1 || echo 'upgrade refused'
tail -n 1 /data/quiet/docker-compose.yml
echo '== quoted'
sed -i -e 's|^NTFY_URL=.*|NTFY_URL="https://ntfy.invalid/x" # mine|' -e "s|^NTFY_TOKEN=.*|NTFY_TOKEN='tk\`$abc'|" /data/quiet/.env
md5sum /data/quiet/.env
`$quiet remote 2>&1
md5sum /data/quiet/.env
grep '^NTFY_TOKEN' /data/quiet/.env
`$quiet check 2>&1
"@
    $found, $plain, $quoted = $found -split '== plain http|== quoted'
    # Compose takes the quotes off, and without them it would read the $ in the token as its own
    $sums = [regex]::Matches($quoted, '(?m)^[0-9a-f]{32}') | ForEach-Object Value
    Assert-That 'the remote keeps a topic and token that were quoted by hand as they are, and reads them as Compose does' `
        ($sums.Count -eq 2 -and $sums[0] -eq $sums[1] -and $quoted -match "(?m)^NTFY_TOKEN='tk\`$abc'$" -and
        $quoted -notmatch 'PROBLEM: NTFY') $quoted
    Assert-That 'the remote finds a topic over plain http too, and would stop an upgrade' `
        ($plain -match 'PROBLEM: NTFY_URL in .env is not an https address' -and $plain -match 'Nothing has been backed up or changed' -and
        $plain -match 'backup refused' -and $plain -match 'no backups' -and $plain -notmatch 'note:    NTFY_ALLOW_HTTP') $plain
    Assert-That 'nor does it replace a file there when its upgrade is run by hand' `
        ($plain -match 'Nothing has been changed\.' -and $plain -match 'upgrade refused' -and $plain -match '(?m)^# mine$' -and
        $plain -notmatch 'Replaced') $plain
    Assert-That 'the remote can be set up with nowhere to send alerts either' `
        ($found -match 'This machine will send no alerts' -and $found -match 'ok:      the files are right' -and
        $found -match '(?m)^note:    no alerts are set up' -and $found -notmatch 'warning:') $found
    Assert-That 'but not with a token and no topic' ($found -match 'PROBLEM: NTFY_URL in .env is empty') $found
    $axfr = "dig +tries=1 +time=3 @$remote AXFR example.com -y hmac-sha256"
    # the key of another zone
    $unusedName = "example.org.$remote"
    $unused = [regex]::Match($saved, 'data-copy="([A-Za-z0-9+/]{43}=)"').Groups[1].Value
    Wait-For 'home answers again' 'check-provider' "dig +short +tries=1 +time=2 @$remote SOA example.com" 'ns1.example.net'
    # one at a time, because only the last refusal for a zone is shown
    Invoke-In 'check-provider' "dig +tries=1 +time=3 @$remote AXFR example.com || true" | Out-Null
    $told = Invoke-In 'check-home' $check
    Assert-That 'check finds a provider that uses no key' ($told -match "at $([regex]::Escape($provider)) asked for example.com without a key") $told
    $page = Get-ZoneSettings
    Assert-That "and so do the zone's settings" ($page -match 'Home refused Pretend at .* without a key') $page
    Invoke-In 'check-provider' "${axfr}:strange-key:$unused || true; ${axfr}:${unusedName}:$unused || true" | Out-Null
    $told = Invoke-In 'check-home' $check
    Assert-That 'check names a key that home does not have' ($told -match 'uses the key name strange-key,') $told
    Assert-That 'check names a key that Rivendell does not use' ($told -match "with the key $([regex]::Escape($unusedName)), but Rivendell") $told
    $page = Get-ZoneSettings
    Assert-That "and so do the zone's settings" ($page -match "Home refused Pretend at .* with the key $([regex]::Escape($unusedName)),") $page
    Invoke-In 'check-provider' "${axfr}:${keyName}:$unused || true" | Out-Null
    $page = Get-ZoneSettings
    Assert-That "the zone's settings find a wrong secret" ($page -match "wrong secret for the key $([regex]::Escape($keyName))") $page

    Write-Host '== The provider' -ForegroundColor Cyan
    $tsig = "key ""$keyName"" { algorithm hmac-sha256; secret ""$secret""; };"
    Invoke-In 'check-provider' @"
mkdir -p /zones /www/cgi-bin
chown named /zones
cat > /etc/bind/named.conf <<END
$tsig
options {
    directory "/zones"; pid-file none; listen-on { $provider; }; listen-on-v6 { none; };
    recursion no; dnssec-validation no; notify no;
};
zone "example.com" { type secondary; file "example.com"; primaries { $remote key "$keyName"; }; };
END
named -u named -L /tmp/named.log
cat > /www/cgi-bin/ntfy <<'END'
#!/bin/sh
case "`$HTTP_AUTHORIZATION" in *wrong*) printf 'Status: 403 Forbidden\r\n\r\n'; exit ;; esac
echo "`$HTTP_AUTHORIZATION `$(cat)" >> /tmp/ntfy
printf 'Content-Type: text/plain\r\n\r\n'
END
chmod +x /www/cgi-bin/ntfy
httpd -p 80 -h /www
"@ | Out-Null
    Wait-For 'the provider copies the zone' 'check-provider' "dig +short @$provider SOA example.com" 'ns1.example.net'
    $page = Get-ZoneSettings
    Assert-That "the zone's settings forget the refusal" ($page -match 'Set up at Pretend' -and $page -notmatch 'Home refused Pretend at') $page
    Send-Form '/zones/1/records/new' @{ type = 'A'; name = 'www'; data = '192.0.2.1'; ttl = '300' } | Out-Null
    # it would look by itself only after the SOA refresh time, an hour
    Wait-For 'the provider is told of a change, and copies it' 'check-provider' "dig +short @$provider www.example.com" '192.0.2.1' 30
    $log = Invoke-In 'check-provider' 'grep "received notify" /tmp/named.log'
    foreach ($name in 'home', 'remote') {
        $told = Invoke-In "check-$name" $check
        Assert-That "check finds the tunnel up at $name" ($told -match 'the tunnel is up') $told
        if ($name -eq 'home') { Assert-That 'and that the provider has copied the zone' ($told -match "copied a zone with the key $([regex]::Escape($keyName))") $told }
        if ($name -eq 'home') { Assert-That 'and forgets that it was refused before' ($told -notmatch "without a key|$([regex]::Escape($unusedName))") $told }
        else { Assert-That 'and nothing wrong' ($told -match 'Everything here works' -and $told -match 'home answers') $told }
        Assert-That 'and notes that plain http is allowed' `
            ($told -match '(?m)^note:    NTFY_ALLOW_HTTP is on') $told
    }
    $told = Invoke-In 'check-remote' 'cd /data/rivendell; ./rv check example.com 2>&1 || true'
    Assert-That 'check finds a zone that home has' ($told -match 'home answers for example.com') $told
    $told = Invoke-In 'check-remote' 'cd /data/rivendell; ./rv check other.example 2>&1 || true'
    Assert-That 'check says that home does not have a zone' ($told -match "Home doesn't answer for other.example") $told
    $told = Invoke-In 'check-remote' "cd /data/rivendell; touch v.key; $check; rm v.key"
    Assert-That 'a warning does not stop check from saying that it works' ($told -match 'Everything here works, with 1 warning') $told
    Assert-That "NOTIFY comes from the remote's address, with the key" ($log -match [regex]::Escape($remote) -and $log -match [regex]::Escape($keyName)) $log

    # the app asks home and the provider directly, and not through the tunnel
    $end = (Get-Date).AddSeconds(90)
    do {
        Start-Sleep -Seconds 2
        $page = [Net.WebUtility]::HtmlDecode((Invoke-WebRequest "$base/" -Headers $user).Content)
        $seen = $page -match 'Home ✓' -and $page -match 'Pretend 1/1 ✓'
    } while (-not $seen -and (Get-Date) -lt $end)
    Assert-That 'the app sees that home and the provider are up to date' $seen $page

    $axfr = "dig +tries=1 +time=3 @$remote AXFR example.com"
    $withKey = "$axfr -y hmac-sha256:${keyName}:$secret"
    Assert-That 'a transfer with the key works' ((Invoke-In 'check-provider' $withKey) -match '192\.0\.2\.1')
    Assert-That 'a transfer without the key is refused' ((Invoke-In 'check-provider' "$axfr || true") -match 'Transfer failed')

    # the same machine as a provider that doesn't support TSIG, which only its own zone lets in without a key (#215)
    Send-Form '/providers/new' @{
        kind = 'Other'; name = 'Keyless'; nameservers = 'ns2.example.net'; 'ns-addresses' = $provider; 'tsig-asked' = 'yes'
    } | Out-Null
    $id = [regex]::Match((Send-Form '/zones/new' @{ name = 'keyless.example'; providers = '3' }), '/zones/(\d+)/settings').Groups[1].Value
    $page = Get-ZoneSettings $id
    Assert-That 'a zone at a provider without TSIG has no key' `
        ($page -match 'Set up at Keyless' -and $page -notmatch 'TSIG secret') $page
    Wait-For 'it can copy its zone without a key' 'check-provider' `
        "dig +tries=1 +time=3 @$remote AXFR keyless.example" 'ns2.example.net'
    $told = Invoke-In 'check-home' $check
    Assert-That 'and check says so' ($told -match "at $([regex]::Escape($provider)) copied keyless.example without a key") $told
    Assert-That 'and the other zone still needs one' ((Invoke-In 'check-provider' "$axfr || true") -match 'Transfer failed')
    foreach ($query in $withKey, "dig +tries=1 +time=3 @$remote SOA example.com", "dig +tcp +tries=1 +time=3 @$remote SOA example.com") {
        $answer = Invoke-In 'check-stranger' "$query || true"
        Assert-That 'a stranger gets no answer' ($answer -match 'timed out|no servers could be reached' -and $answer -notmatch 'status:') $answer
    }

    Write-Host '== The firewalls' -ForegroundColor Cyan
    $relay = 'docker exec rivendell-relay-relay-1'
    $open = { param($target, $port) "nc -z -w 3 $target $port && echo open || echo closed" }
    # what './rv check' does on the remote
    $dig = 'cd /data/rivendell && docker compose exec -T relay dig +short @10.18.7.2 -p 5353 SOA example.com'
    Assert-That 'home answers the relay through the tunnel' ((Invoke-In 'check-remote' $dig) -match 'ns1.example.net')
    Assert-That 'the tunnel reaches BIND' ((Invoke-In 'check-remote' "$relay sh -c '$(& $open 10.18.7.2 5353)'") -eq 'open')
    foreach ($port in 8080, 953) {
        Assert-That "the tunnel can't reach port $port at home" ((Invoke-In 'check-remote' "$relay sh -c '$(& $open 10.18.7.2 $port)'") -eq 'closed')
    }
    # from a neighbour on the same Docker network, which is all that Caddy is
    Assert-That 'Caddy reaches the app' ((Invoke-In 'check-home' "docker exec caddy sh -c '$(& $open rivendell 8080)'") -eq 'open')
    Assert-That "Caddy can't reach BIND" ((Invoke-In 'check-home' "docker exec caddy sh -c '$(& $open rivendell 5353)'") -eq 'closed')
    $inApp = 'docker exec rivendell-app-1'
    $address = Invoke-In 'check-home' "$inApp wget -T 3 -qO- http://10.18.7.1:8080"
    Assert-That 'home is told its own address' ($address -match "\t$([regex]::Escape($homeIp)):\d+$") $address
    # these addresses are for documentation, so the app must refuse this one, but naming it proves that it asked
    Wait-For 'and the app asks for it' 'check-home' 'docker logs rivendell-app-1 2>&1' "sees home at $([regex]::Escape($homeIp))," 90
    Assert-That "the remote's host can't ask for it" ((Invoke-In 'check-remote' (& $open 172.30.53.2 8080)) -eq 'closed')
    Assert-That 'and nor can a stranger' ((Invoke-In 'check-stranger' (& $open $remote 8080)) -eq 'closed')

    Write-Host '== Test alerts' -ForegroundColor Cyan
    $test = 'cd /data/rivendell; ./rv alerts test 2>&1 || true'
    foreach ($name in 'home', 'remote') {
        $told = Invoke-In "check-$name" $test
        Assert-That "a test alert is sent from $name" ($told -match 'Sent. Check that it arrived') $told
    }
    $testRemote = { [Net.WebUtility]::HtmlDecode((Send-Form '/status/test-remote' @{})) }
    $page = [Net.WebUtility]::HtmlDecode((Send-Form '/status/test-home' @{}))
    Assert-That 'and from the status page' ($page -match 'Sent. Check that it arrived') $page
    $page = & $testRemote
    Assert-That 'and from the remote by the status page' ($page -match 'Sent. Check that it arrived') $page
    $page = & $testRemote
    Assert-That 'but not twice in a minute' ($page -match 'only one test a minute') $page
    $sent = Invoke-In 'check-provider' 'cat /tmp/ntfy'
    Assert-That 'and ntfy got each of them, which says where it is from' `
        ([regex]::Matches($sent, 'Bearer check-token Test alert from home').Count -eq 2 -and
        [regex]::Matches($sent, 'Bearer check-token Test alert from the remote').Count -eq 2) $sent
    $told = Invoke-In 'check-home' "$inApp wget -T 3 -qO- http://10.18.7.1:8080/cgi-bin/test-alert 2>&1 || true"
    Assert-That 'only a POST can ask for one' ($told -match ' 405 ') $told
    # as in a version from before the relay could do this
    Invoke-In 'check-remote' "$relay mv /srv/address/cgi-bin/test-alert /srv/test-alert" | Out-Null
    $page = & $testRemote
    Invoke-In 'check-remote' "$relay mv /srv/test-alert /srv/address/cgi-bin/test-alert" | Out-Null
    Assert-That 'the page says if the remote is too old' ($page -match "The remote's version is too old") $page
    # the container has the settings that it started with
    $told = Invoke-In 'check-remote' "cd /data/rivendell; ./rv alerts --ntfy-url '' 2>&1; $test"
    Assert-That 'with no topic, nothing is sent' ($told -match 'No alerts are set up on this machine') $told
    $told = Invoke-In 'check-remote' @"
cd /data/rivendell
sed -i -e 's|^NTFY_URL=.*|NTFY_URL=http://$provider/cgi-bin/ntfy|' -e 's/^NTFY_TOKEN=.*/NTFY_TOKEN=wrong-token/' .env
$test
"@
    Assert-That 'and it says if the settings have changed since the start' ($told -match "hasn't started again") $told
    $told = Invoke-In 'check-remote' "cd /data/rivendell; docker compose up -d --no-build --wait 2>&1; $test"
    Assert-That 'a wrong token is found' ($told -match "couldn't be sent: ntfy answered 403" -and $told -notmatch 'wrong-token') $told
    Wait-For 'the tunnel is up again' 'check-home' "$inApp wget -T 3 -qO- http://10.18.7.1:8080 2>&1" "$([regex]::Escape($homeIp)):" 180
    $page = & $testRemote
    Assert-That 'and by the status page' ($page -match 'On the remote, ntfy answered 403') $page
    Invoke-In 'check-remote' @"
cd /data/rivendell
./rv alerts --ntfy-url http://$provider/cgi-bin/ntfy --ntfy-token check-token 2>&1
"@ | Out-Null
    Wait-For 'the tunnel is up after the right token is back' 'check-home' "$inApp wget -T 3 -qO- http://10.18.7.1:8080 2>&1" "$([regex]::Escape($homeIp)):" 180
    # the relay has just started, so the limit doesn't apply. Nothing answers at that address
    $told = Invoke-In 'check-home' "$inApp wget -T 20 -qO- --header 'Proxy: http://127.0.0.1:1' --post-data '' http://10.18.7.1:8080/cgi-bin/test-alert"
    Assert-That "home can't choose where the remote sends it" ($told -eq 'sent') $told

    Write-Host '== Upgrading' -ForegroundColor Cyan
    $running = 'docker ps --quiet --no-trunc | sort | md5sum'
    $told = Invoke-In 'check-home' "cd /data/rivendell; $running; ./rv upgrade 0.0.0 2>&1 || true; $running"
    $sums = [regex]::Matches($told, '(?m)^[0-9a-f]{32}') | ForEach-Object Value
    Assert-That 'a version that is not there changes nothing' `
        ($told -match 'Nothing has been changed' -and $sums.Count -eq 2 -and $sums[0] -eq $sums[1]) $told
    foreach ($name in 'remote', 'home') {
        $told = Invoke-In "check-$name" 'cd /data/rivendell; ./rv upgrade 0.0.0 2>&1 || true'
        Assert-That "and $name shows why" ($told -match '(?m)^Downloading rivendell-setup 0\.0\.0\.\.\. failed\n.*\S.*\nThere is no version') $told
    }
    # a question from Compose would be hidden, and the upgrade would wait for an answer with Rivendell stopped (#145)
    $told = Invoke-In 'check-remote' @'
mkdir -p /tmp/asks
cat > /tmp/asks/docker <<'END'
#!/bin/sh
case "$1" in pull) read -r answer; echo "answer: [$answer]"; exit 1 ;; esac
exec /usr/local/bin/docker "$@"
END
chmod +x /tmp/asks/docker
cd /data/rivendell
echo yes | PATH=/tmp/asks:$PATH ./rv upgrade 0.0.0 2>&1 || true
'@
    Assert-That 'an upgrade never waits for an answer to what it hides' ($told -match 'answer: \[\]') $told
    # Compose warns that 'version' is obsolete, which must not hide the remote's answer
    $told = Invoke-In 'check-home' @"
cd /data/rivendell
echo 'version: "3"' > docker-compose.override.yml
docker compose ps --quiet 2>&1 > /dev/null
$running; ./rv upgrade 99.0.0 2>&1 || true; $running
rm docker-compose.override.yml
"@
    $sums = [regex]::Matches($told, '(?m)^[0-9a-f]{32}') | ForEach-Object Value
    Assert-That 'home is not upgraded before the remote' `
        ($told -match 'obsolete' -and $told -match "upgrade the remote first. It has $([regex]::Escape($version))\." -and
        $sums.Count -eq 2 -and $sums[0] -eq $sums[1]) $told
    # as in a version from before the relay had this file
    Invoke-In 'check-remote' "$relay mv /srv/address/version /srv/version" | Out-Null
    $told = Invoke-In 'check-home' "cd /data/rivendell; ./rv upgrade $version 2>&1 || true"
    Invoke-In 'check-remote' "$relay mv /srv/version /srv/address/version" | Out-Null
    Assert-That 'nor if the remote is too old to say its version' ($told -match 'upgrade the remote first. It has a version that is too old') $told
    # as from a remote that has been taken over: the old check let through anything with a digit and two dots (#152)
    Invoke-In 'check-remote' "$relay sh -c 'cp /srv/address/version /srv/version; printf ""0.0.1\033[2J"" > /srv/address/version'" | Out-Null
    $told = Invoke-In 'check-home' 'cd /data/rivendell; ./rv upgrade 99.0.0 2>&1 || true'
    Invoke-In 'check-remote' "$relay mv /srv/version /srv/address/version" | Out-Null
    Assert-That 'and an answer that is not a version is never printed' `
        ($told -notmatch "`e" -and $told -notmatch '0\.0\.1' -and $told -match "The remote didn't say which version it has" -and
        $told -match 'Nothing has been changed') $told
    # the tunnel can be down just after the remote is upgraded, so home must go on if it is told that it has been, and only
    # then (#199). It stops at the version, which isn't there
    Invoke-In 'check-remote' 'cd /data/rivendell && docker compose stop' | Out-Null
    $told = Invoke-In 'check-home' 'cd /data/rivendell; ./rv upgrade 0.0.0 2>&1 || true'
    $sure = Invoke-In 'check-home' 'cd /data/rivendell; ./rv upgrade 0.0.0 --remote-upgraded 2>&1 || true'
    Invoke-In 'check-remote' 'cd /data/rivendell && docker compose up -d --no-build --wait' | Out-Null
    Assert-That 'nor if the remote does not answer' `
        ($told -match 'You need to upgrade the remote first' -and $told -match 'add --remote-upgraded' -and
        $told -match 'Nothing has been changed' -and $told -notmatch 'There is no version') $told
    Assert-That 'unless it is told that the remote has been upgraded' `
        ($sure -match 'There is no version 0\.0\.0' -and $sure -notmatch 'upgrade the remote first') $sure
    # what Docker says about each container, and a line of the difference in docker-compose.yml
    $loud = 'Container rivendell|(?m)^-# mine'
    # Before this version plain http needed no leave, and this one doesn't start without it, which on the remote cuts
    # the providers off from home. The override keeps what is running as it was, as an older version would be (#153)
    $allow = @{ remote = 'relay', 'NTFY_ALLOW_HTTP'; home = 'app', 'Rivendell__NtfyAllowHttp' }
    foreach ($name in 'remote', 'home') {
        $service, $setting = $allow[$name]
        $told = Invoke-In "check-$name" @"
cd /data/rivendell
printf 'services:\n  ${service}:\n    environment:\n      - $setting=true\n' > docker-compose.override.yml
sed -i 's/^NTFY_ALLOW_HTTP=.*/NTFY_ALLOW_HTTP=false/' .env
ls -A v/backup | wc -l
$running; ./rv upgrade $version --remote-upgraded 2>&1 || true; $running
ls -A v/backup | wc -l
sed -i 's/^NTFY_ALLOW_HTTP=.*/NTFY_ALLOW_HTTP=true/' .env
rm docker-compose.override.yml
"@
        $sums = [regex]::Matches($told, '(?m)^[0-9a-f]{32}') | ForEach-Object Value
        Assert-That "$name is not upgraded with a topic over plain http that is not allowed, and says both ways out" `
            ($told -match '(?m)^Backing up\.\.\. failed$' -and $told -match 'NTFY_URL in .env is not an https address' -and
            $told -match './rv alerts' -and $told -match 'NTFY_ALLOW_HTTP=true') $told
        Assert-That 'and the old version is started again, with nothing changed' `
            ($told -match '(?m)^Starting Rivendell again\.\.\. done$' -and $told -match 'nothing has been changed' -and
            @([regex]::Matches($told, '(?m)^\s*\d+$') | ForEach-Object { $_.Value.Trim() } | Select-Object -Unique).Count -eq 1 -and $sums.Count -eq 2 -and $sums[0] -eq $sums[1]) $told
    }
    foreach ($name in 'remote', 'home') {
        # the images are there already, so it uses those and not published ones
        $mine = "cd /data/rivendell; echo '# mine' >> docker-compose.yml"
        $told = Invoke-In "check-$name" "$mine; ./rv upgrade $version --remote-upgraded --verbose 2>&1 || true"
        Assert-That "$name shows everything if it is asked to" `
            ($told -cmatch 'Container rivendell' -and $told -cmatch '(?m)^-# mine') $told
        $told = Invoke-In "check-$name" "$mine; ./rv upgrade $version --remote-upgraded 2>&1 || true; ls -A v/backup/*"
        $missing = 'Stopping Rivendell', 'Backing up', 'Replacing the files', "Starting $version" |
            Where-Object { $told -notmatch "(?m)^$([regex]::Escape($_))\.\.\. done$" }
        Assert-That "but $name is quiet otherwise, with a line for each step" ($told -cnotmatch $loud -and -not $missing) $told
        Assert-That 'and says what to do about changes to docker-compose.yml' ($told -match 'put them in docker-compose.override.yml') $told
        Assert-That "$name can be upgraded with one command" ($told -match 'the tunnel is up' -and $told -notmatch "didn't start|couldn't") $told
        Assert-That 'and is backed up first' ($told -match 'Backed up as \d' -and $told -match '(?m)^v$' -and $told -match '(?m)^\.env$') $told
    }
    Write-Host '== Backing up and restoring' -ForegroundColor Cyan
    # the setup container knows the time zone only from rv, and Alpine has none, which is UTC
    $told = Invoke-In 'check-home' "$check; ./rv home 2>&1; docker compose up -d --no-build --wait 2>&1; grep ^BF_TZ= .env; $check"
    Assert-That "check finds that the backups have another time zone, and './rv home' puts it right" `
        ([regex]::Matches($told, "this server's is UTC\.").Count -eq 1 -and $told -match '(?m)^BF_TZ=UTC$') $told
    Assert-That 'and check looks at the container that makes them' ($told -match 'backup is running') $told
    # as the daily one does, at its time and not now
    $told = Invoke-In 'check-home' @'
cd /data/rivendell
mkdir -m 700 v/backup/2020-01-01-2300 v/backup/mine
mkdir v/extra && touch v/extra/file # someone's own, which must not stop a restore
docker compose exec -T backup sh -c '
    grep "setup.nu backup" /etc/crontabs/root
    $(sed -n "s|^0 23 \* \* \* \(.*\) > /proc.*|\1|p" /etc/crontabs/root)' < /dev/null 2>&1
ls -l v/backup
docker compose exec -T -u www app ls /backup/mine < /dev/null 2>&1 || echo 'the app is refused'
'@
    Assert-That 'the daily container makes a backup, and deletes only old ones' `
        ($told -match '0 23 \* \* \*' -and $told -match 'Backed up as \d' -and $told -notmatch '2020-01-01' -and $told -match ' mine') $told
    Assert-That 'and only root can open one' ($told -match 'the app is refused' -and $told -notmatch '(?m)^d.{3}(?!------).* 20\d\d-\d\d-\d\d-\d{4}') $told
    $name = [regex]::Match($told, 'Backed up as (\S+)\. ').Groups[1].Value
    $page = [Net.WebUtility]::HtmlDecode((Invoke-WebRequest "$base/backups" -Headers $user).Content)
    Assert-That 'and the app shows the command that restores it' ($page -match "data-copy=""\./rv restore $name""") $page

    # a record that the backup doesn't have, which the provider must lose again
    Send-Form '/zones/1/records/new' @{ type = 'A'; name = 'later'; data = '192.0.2.9'; ttl = '300' } | Out-Null
    Wait-For 'the provider has a record from after the backup' 'check-provider' "dig +short @$provider later.example.com" '192.0.2.9' 60
    $told = Invoke-In 'check-home' @"
cd /data/rivendell
echo 'services: {}' > docker-compose.override.yml
sed -i 's/^NTFY_TOKEN=.*/NTFY_TOKEN=lost/' .env
stat -c 'mode %a %u' . > /tmp/before
sed -i 's|^BACKUP_PATH=.*|BACKUP_PATH="./v/backup"|' .env
./rv backup 2>&1 || true
sed -i 's|^BACKUP_PATH=.*|BACKUP_PATH=./v/backup|' .env
./rv restore 2020-01-01-2300 2>&1 || echo refused
./rv restore $name 2>&1 || true
stat -c 'mode %a %u' . | cmp - /tmp/before && echo 'folder is the same'
ls -A; grep ^NTFY_TOKEN= .env
"@
    $missing = 'Stopping Rivendell', 'Backing up what is there now', "Restoring $name", 'Starting Rivendell' |
        Where-Object { $told -notmatch "(?m)^$([regex]::Escape($_))\.\.\. done$" }
    Assert-That 'a place for backups that Compose reads in another way is refused' ($told -match 'BACKUP_PATH in .env must start') $told
    Assert-That 'a backup that is not there changes nothing' ($told -match 'There is no backup called 2020-01-01-2300' -and $told -match '(?m)^refused$') $told
    Assert-That 'a backup is restored with one command' (-not $missing -and $told -match 'the tunnel is up') $told
    Assert-That 'with the settings, and without what was not there then' `
        ($told -match 'NTFY_TOKEN=check-token' -and $told -notmatch '(?m)^docker-compose.override.yml$' -and $told -match 'folder is the same') $told
    Wait-For 'the provider takes the restored records' 'check-provider' `
        "dig +short @$provider www.example.com; dig @$provider later.example.com | grep -o NXDOMAIN" "192\.0\.2\.1\s+NXDOMAIN" 180

    # home is started only once the remote waits for it, as when someone upgrades one and then the other (#116). The relay
    # forgets what it has told ntfy when it restarts, so ntfy must too, or they would never agree below
    Invoke-In 'check-remote' 'cd /data/rivendell && docker compose stop' | Out-Null
    Invoke-In 'check-home' 'cd /data/rivendell && docker compose stop' | Out-Null
    Invoke-In 'check-provider' ': > /tmp/ntfy; chmod 666 /tmp/ntfy' | Out-Null
    Invoke-In 'check-remote' @'
cd /data/rivendell
docker compose up -d --no-build --wait
nohup ./rv check > /tmp/waited 2>&1 < /dev/null &
'@ | Out-Null
    Wait-For 'check waits for home when the relay has only just started' 'check-remote' 'cat /tmp/waited' 'waiting for home'
    Invoke-In 'check-home' 'cd /data/rivendell && docker compose up -d --no-build --wait' | Out-Null
    Wait-For 'and finds nothing wrong once home is there' 'check-remote' 'cat /tmp/waited' 'Everything here works\.'
    Wait-For 'the provider gets answers after the upgrade' 'check-provider' "dig +short +tries=1 +time=2 @$remote SOA example.com" 'ns1.example.net'
    # upgrading home stops it for long enough here to send alerts, which aren't those that the restarts must send
    Wait-For 'the relay sees that home answers' 'check-remote' `
        '[ "$(docker logs rivendell-relay-relay-1 2>&1 | grep -o "Home answers\|Home did not answer" | tail -n 1)" != "Home did not answer" ] && echo settled' 'settled'
    Wait-For 'ntfy knows that home answers after the upgrade' 'check-provider' `
        'touch /tmp/ntfy; [ $(grep -c "has stopped" /tmp/ntfy) = $(grep -c "is answering" /tmp/ntfy) ] && echo settled' 'settled'
    Invoke-In 'check-provider' ': > /tmp/ntfy; chmod 666 /tmp/ntfy' | Out-Null

    Write-Host '== Restarts' -ForegroundColor Cyan
    $soa = "dig +short +tries=1 +time=2 @$remote SOA example.com"
    Invoke-In 'check-remote' 'docker stop rivendell-relay-relay-1' | Out-Null
    Invoke-In 'check-home' 'cd /data/rivendell && docker compose restart wg' | Out-Null
    $told = Invoke-In 'check-home' $check
    $page = & $testRemote
    Invoke-In 'check-remote' 'docker start rivendell-relay-relay-1' | Out-Null
    Assert-That 'and the status page says to test its alerts from there' ($page -match 'run ./rv alerts test there') $page
    Assert-That 'check says that the remote is not answering' ($told -match "The remote isn't answering") $told
    Wait-For 'the provider gets answers after WireGuard restarts' 'check-provider' $soa 'ns1.example.net'
    Wait-For 'and so does the app' 'check-home' 'wget -S -qO- http://127.0.0.1/ 2>&1' '401'

    docker stop check-home | Out-Null
    Wait-For 'ntfy is told that home has stopped' 'check-provider' 'cat /tmp/ntfy' 'Bearer check-token Home has stopped'
    docker start check-home | Out-Null
    Wait-For 'the provider gets answers after home restarts' 'check-provider' $soa 'ns1.example.net' 180
    Wait-For 'and so does the app' 'check-home' 'wget -S -qO- http://127.0.0.1/ 2>&1' '401'
    Wait-For 'ntfy is told that home answers again' 'check-provider' 'cat /tmp/ntfy' 'Bearer check-token Home is answering'
    $sent = @((Invoke-In 'check-provider' 'cat /tmp/ntfy') -split "`n")
    Assert-That 'ntfy is told each thing once' (@($sent | Group-Object | Where-Object Count -gt 1).Count -eq 0) ($sent -join "`n")

    Write-Host '== Alerts from the app' -ForegroundColor Cyan
    # at once, and not after ten minutes. The relay sends alerts too, because BIND has stopped
    Invoke-In 'check-home' @'
cd /data/rivendell
cat > docker-compose.override.yml <<'END'
services:
  app:
    environment:
      - Rivendell__BindAlertAfter=00:00:00
END
./rv alerts --ntfy-url http://PROVIDER/cgi-bin/ntfy --ntfy-token new-token 2>&1
docker compose stop bind
'@.Replace('PROVIDER', $provider) | Out-Null
    Wait-For 'the app answers with the new setting' 'check-home' 'wget -S -qO- http://127.0.0.1/ 2>&1' '401'
    # Docker gives Caddy's port another number each time home starts
    $base = 'http://' + (docker port check-home 80/tcp | Select-Object -First 1)
    Send-Form '/zones/1/records/new' @{ type = 'A'; name = 'untold'; data = '192.0.2.1'; ttl = '300' } | Out-Null
    Wait-For 'ntfy is told that BIND has not been told about a change' 'check-provider' 'cat /tmp/ntfy' `
        "Bearer new-token example.com: BIND still hasn't been told about a change"

    Write-Host 'Deploy check passed.' -ForegroundColor Green
}
catch {
    # the containers are about to go, and on GitHub nobody can look at them (#74)
    foreach ($name in 'remote', 'home') {
        Write-Host "== What the containers on $name said" -ForegroundColor Cyan
        Format-Script @'
for id in $(docker ps --all --quiet); do
    docker inspect --format '-- {{ .Name }}: {{ .State.Status }} {{ json .State.Health }}' $id
    docker logs --tail 40 $id 2>&1
done
'@ | docker exec -i "check-$name" sh 2>&1 | Out-Host
    }
    throw
}
finally {
    if (-not $Keep) { Remove-All }
}

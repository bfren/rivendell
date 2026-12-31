#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Deploy check: run both ends of the tunnel from the files in deploy/, with a pretend provider, and test them.

.DESCRIPTION
    The remote machine and home are each a container that runs Docker, so the compose files run as they would on two
    machines. It is slow, so it has only what needs them: setup-check.ps1 tests what the setup image and './rv' do by
    themselves, in seconds (#238).
    Passes only if:
      - the setup image makes files that work;
      - './rv upgrade' works on both machines, the remote first, and home refuses to go before it;
      - the daily container copies the database while the app has it open, and './rv restore' puts everything back with a
        serial that the provider takes;
      - the relay stops if a setting is missing or wrong, or its firewall can't be loaded, but starts without alerts;
      - Caddy and bfren/caddy-proxy reach the app, which refuses a user name that a browser sent, or that anything sent
        without the proxy's secret;
      - both send pages and stylesheets compressed;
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
      - a test alert can be sent from both machines, and from the remote by the app;
      - a topic over plain http is refused by the relay, unless NTFY_ALLOW_HTTP allows it.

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
        Invoke-In "check-$name" "sed -i 's/^NTFY_ALLOW_HTTP=.*/NTFY_ALLOW_HTTP=true/' /data/rivendell/.env" | Out-Null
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
        'Caddy with Authentik' = 'http://127.0.0.1/', 'Cookie: check-user=1'
    }
    foreach ($login in $logins.Keys) {
        $url, $header = $logins[$login]
        $get = "wget --no-check-certificate -S -qO- $url 2>&1 --header"
        Wait-For "$login lets the right user in" 'check-home' "$get '$header'" ' 200 '
        $forged = Invoke-In 'check-home' "$get 'X-Authentik-Username: forged' || true"
        Assert-That "$login refuses a user name from a browser" ($forged -match ' 401 ' -and $forged -notmatch ' 200 ') $forged
        # the app compresses nothing itself, so the proxy must (#282)
        foreach ($path in '', 'lib/tabler/tabler.min.css') {
            $sent = Invoke-In 'check-home' `
                "wget --no-check-certificate -S -qO /dev/null --header '$header' --header 'Accept-Encoding: gzip' $url$path 2>&1"
            Assert-That "$login compresses /$path" ($sent -match ' 200 ' -and $sent -match 'Content-Encoding: gzip') $sent
        }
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

    # what someone would run when it doesn't work, for the mistakes that only BIND's log shows (#65)
    $check = 'cd /data/rivendell; ./rv check 2>&1 || true'
    $axfr = "dig +tries=1 +time=3 @$remote AXFR example.com -y hmac-sha256"
    # the key of another zone
    $unusedName = "example.org.$remote"
    $unused = [regex]::Match($saved, 'data-copy="([A-Za-z0-9+/]{43}=)"').Groups[1].Value
    Wait-For 'home answers' 'check-provider' "dig +short +tries=1 +time=2 @$remote SOA example.com" 'ns1.example.net'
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
    $letIn = Invoke-In 'check-home' "$inApp wget -T 3 -qO- http://10.18.7.1:8080/secondaries"
    Assert-That 'home is told which addresses the relay lets in' ($letIn -match "(^|,)$([regex]::Escape($provider))(,|\s|$)") $letIn
    $end = (Get-Date).AddSeconds(90)
    do {
        Start-Sleep -Seconds 2
        $page = [Net.WebUtility]::HtmlDecode((Invoke-WebRequest "$base/status" -Headers $user).Content)
        $seen = $page -match 'The relay lets in only the providers that zones use'
    } while (-not $seen -and (Get-Date) -lt $end)
    Assert-That 'and the status page says that they are right' $seen $page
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
    # in a container of its own, because the relay reads its settings only when it starts, and home then takes a while to
    # find it again
    $told = docker run --rm --network rivendell-check --entrypoint /etc/rivendell/test-alert `
        -e "NTFY_URL=http://$provider/cgi-bin/ntfy" -e NTFY_TOKEN=wrong-token -e NTFY_ALLOW_HTTP=true $relayImage 2>&1
    Assert-That 'the relay finds that a token is wrong' (($told -join "`n") -match '(?m)^ntfy answered 403$') ($told -join "`n")
    # without the limit of one a minute. Nothing answers at that address
    Invoke-In 'check-remote' "$relay rm /run/alert-tested" | Out-Null
    $told = Invoke-In 'check-home' "$inApp wget -T 20 -qO- --header 'Proxy: http://127.0.0.1:1' --post-data '' http://10.18.7.1:8080/cgi-bin/test-alert"
    Assert-That "home can't choose where the remote sends it" ($told -eq 'sent') $told

    Write-Host '== Upgrading' -ForegroundColor Cyan
    # Compose warns that 'version' is obsolete, which must not hide the remote's answer
    $running = 'docker ps --quiet --no-trunc | sort | md5sum'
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

    # One upgrade of each, the remote first (#116). Home is stopped before that, so that the remote's check has to wait
    # for it. The images are there already, so it uses those and not published ones
    $upgrade = "cd /data/rivendell; echo '# mine' >> docker-compose.yml; ./rv upgrade $version --remote-upgraded"
    Invoke-In 'check-home' 'cd /data/rivendell && docker compose stop' | Out-Null
    Invoke-In 'check-remote' "($upgrade) > /tmp/upgraded 2>&1 < /dev/null &" | Out-Null
    Wait-For 'check waits for home when the relay has only just started' 'check-remote' 'cat /tmp/upgraded' 'waiting for home'
    $told = @{ home = Invoke-In 'check-home' "$upgrade 2>&1 || true; ls -A v/backup/*" }
    Wait-For 'and finds nothing wrong once home is there' 'check-remote' 'cat /tmp/upgraded' 'Everything here works'
    $told.remote = Invoke-In 'check-remote' 'cat /tmp/upgraded; ls -A /data/rivendell/v/backup/*'
    foreach ($name in 'remote', 'home') {
        $missing = 'Stopping Rivendell', 'Backing up', 'Replacing the files', "Starting $version" |
            Where-Object { $told[$name] -notmatch "(?m)^$([regex]::Escape($_))\.\.\. done$" }
        Assert-That "$name can be upgraded with one command" `
            (-not $missing -and $told[$name] -match 'the tunnel is up' -and $told[$name] -notmatch "didn't start|couldn't") $told[$name]
        Assert-That 'which hides what Docker says' ($told[$name] -cnotmatch 'Container rivendell') $told[$name]
        Assert-That 'and is backed up first' `
            ($told[$name] -match 'Backed up as \d' -and $told[$name] -match '(?m)^v$' -and $told[$name] -match '(?m)^\.env$') $told[$name]
    }
    # Stopping home for the upgrade can send alerts. The relay that sent them has gone, so nothing will say that they end
    Invoke-In 'check-provider' ': > /tmp/ntfy; chmod 666 /tmp/ntfy' | Out-Null

    # Stopping any part of home for long enough here sends alerts, which aren't those that the next step must send
    function Clear-Alerts {
        Wait-For 'the relay sees that home answers' 'check-remote' `
            '[ "$(docker logs rivendell-relay-relay-1 2>&1 | grep -o "Home answers\|Home did not answer" | tail -n 1)" != "Home did not answer" ] && echo settled' 'settled'
        Wait-For 'and has told ntfy, if it said that home had stopped' 'check-provider' `
            'grep -o "has stopped\|is answering" /tmp/ntfy | tail -n 1 | grep -q stopped || echo settled' 'settled'
        Invoke-In 'check-provider' ': > /tmp/ntfy; chmod 666 /tmp/ntfy' | Out-Null
    }

    Write-Host '== Backing up and restoring' -ForegroundColor Cyan
    $told = Invoke-In 'check-home' $check
    Assert-That 'check looks at the container that makes backups' ($told -match 'backup is running') $told
    # as the daily one does, at its time and not now
    $told = Invoke-In 'check-home' @'
cd /data/rivendell
mkdir v/extra && touch v/extra/file # someone's own, which must not stop a restore
docker compose exec -T backup sh -c '
    grep "setup.nu backup" /etc/crontabs/root
    $(sed -n "s|^0 23 \* \* \* \(.*\) > /proc.*|\1|p" /etc/crontabs/root)' < /dev/null 2>&1
ls -l v/backup
docker compose exec -T -u www app sh -c 'ls /backup/20*/v' < /dev/null 2>&1 || echo 'the app is refused'
'@
    Assert-That 'the daily container makes a backup' ($told -match '0 23 \* \* \*' -and $told -match 'Backed up as \d') $told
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
./rv restore $name 2>&1 || true
stat -c 'mode %a %u' . | cmp - /tmp/before && echo 'folder is the same'
ls -A; grep ^NTFY_TOKEN= .env
"@
    $missing = 'Stopping Rivendell', 'Backing up what is there now', "Restoring $name", 'Starting Rivendell' |
        Where-Object { $told -notmatch "(?m)^$([regex]::Escape($_))\.\.\. done$" }
    Assert-That 'a backup is restored with one command' (-not $missing -and $told -match 'the tunnel is up') $told
    Assert-That 'with the settings, and without what was not there then' `
        ($told -match 'NTFY_TOKEN=check-token' -and $told -notmatch '(?m)^docker-compose.override.yml$' -and $told -match 'folder is the same') $told
    Wait-For 'the provider takes the restored records' 'check-provider' `
        "dig +short @$provider www.example.com; dig @$provider later.example.com | grep -o NXDOMAIN" "192\.0\.2\.1\s+NXDOMAIN" 180

    Clear-Alerts

    Write-Host '== Restarts' -ForegroundColor Cyan
    $soa = "dig +short +tries=1 +time=2 @$remote SOA example.com"
    Invoke-In 'check-home' 'cd /data/rivendell && docker compose restart wg' | Out-Null
    Wait-For 'the provider gets answers after WireGuard restarts' 'check-provider' $soa 'ns1.example.net'
    Wait-For 'and so does the app' 'check-home' 'wget -S -qO- http://127.0.0.1/ 2>&1' '401'

    Clear-Alerts
    docker stop check-home | Out-Null
    Wait-For 'ntfy is told that home has stopped' 'check-provider' 'cat /tmp/ntfy' 'Bearer check-token Home has stopped'
    docker start check-home | Out-Null
    Wait-For 'the provider gets answers after home restarts' 'check-provider' $soa 'ns1.example.net' 180
    Wait-For 'and so does the app' 'check-home' 'wget -S -qO- http://127.0.0.1/ 2>&1' '401'
    Wait-For 'ntfy is told that home answers again' 'check-provider' 'cat /tmp/ntfy' 'Bearer check-token Home is answering'
    $sent = @((Invoke-In 'check-provider' 'cat /tmp/ntfy') -split "`n")
    Assert-That 'ntfy is told each thing once' (@($sent | Group-Object | Where-Object Count -gt 1).Count -eq 0) ($sent -join "`n")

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

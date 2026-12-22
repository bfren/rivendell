#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Deploy check: run both ends of the tunnel from the files in deploy/, with a pretend provider, and test them.

.DESCRIPTION
    The remote machine and home are each a container that runs Docker, so the compose files run as they would on two
    machines.
    Passes only if:
      - the relay stops if a setting is missing or wrong, or its firewall can't be loaded;
      - Caddy and bfren/caddy-proxy reach the app, which refuses a user name that a browser sent;
      - a provider gets a new zone, with its key, and is told of a change;
      - the app sees that both home and the provider are up to date;
      - nobody else gets an answer, and a provider without the key gets no zone;
      - the tunnel reaches nothing at home but BIND;
      - home is told its own address, which the app asks for, and nobody else can;
      - everything works again after WireGuard's container restarts, and after home does;
      - ntfy is told when home stops answering and when it answers again.

    Docker must be able to run privileged containers.

.EXAMPLE
    ./scripts/deploy-check.ps1
    ./scripts/deploy-check.ps1 -NoBuild -Keep   # use the images that are there, and leave the containers running
#>
param([switch] $Keep, [switch] $NoBuild)

$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

# On Windows without Docker Desktop, use the Docker engine in the default WSL distribution.
if (-not (Get-Command docker -ErrorAction SilentlyContinue) -and (Get-Command wsl -ErrorAction SilentlyContinue)) {
    function docker { $input | wsl --exec docker @args } # --exec, so that no shell reads the arguments
}

$registry = 'quay.io/bfren'
$version = (Get-Content Version -Raw).Trim()
$relayImage = "$registry/rivendell-relay:$version"
$tunnelImage = "$registry/rivendell-tunnel:$version"
$appImage = "$registry/rivendell:$version"
$bind = (Select-String 'image: (.+/bind:.+)' deploy/primary/docker-compose.yml).Matches[0].Groups[1].Value # the one home will run
$proxy = 'quay.io/bfren/caddy-proxy:2.0'
$dind = 'docker:29-dind'
$remote = '198.51.100.10'
$homeIp = '198.51.100.20'
$provider = '198.51.100.53'
$stranger = '198.51.100.66'
$containers = 'check-remote', 'check-home', 'check-provider', 'check-stranger'

# On Windows, PowerShell ends what it pipes with CRLF, so the script ends with a comment for the CR to be part of.
function Format-Script([string] $Script) { $Script.ReplaceLineEndings("`n") + "`n#" }

# Run a script in a container, and return what it writes. Fails if the script does.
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
    docker build -t $relayImage --target relay -f deploy/relay/Dockerfile .
    if ($LASTEXITCODE -ne 0) { throw 'The relay image could not be built.' }
    docker build -t $tunnelImage --target tunnel -f deploy/relay/Dockerfile .
    if ($LASTEXITCODE -ne 0) { throw 'The tunnel image could not be built.' }
    docker build -t $appImage .
    if ($LASTEXITCODE -ne 0) { throw 'The app image could not be built.' }
    docker pull --quiet $bind
    if ($LASTEXITCODE -ne 0) { throw 'The BIND image could not be pulled.' }
    docker pull --quiet caddy:2
    docker pull --quiet $proxy
    if ($LASTEXITCODE -ne 0) { throw 'The proxy images could not be pulled.' }
}

Write-Host '== Settings that the relay must refuse' -ForegroundColor Cyan
$good = @{
    SECONDARIES = $provider; HOME_TUNNEL_IP = '10.18.7.2'; HOME_PORT = '5353'
    CANARY_ZONE = 'example.com'; NTFY_URL = 'http://ntfy.invalid'; NTFY_TOKEN = 'token'
}
$bad = @(
    @{ SECONDARIES = '' }, @{ SECONDARIES = 'ns1.example.net' }, @{ SECONDARIES = "$provider,192.0.2.0/24" },
    @{ SECONDARIES = '192.0.2.256' }, @{ SECONDARIES = "$provider," }, @{ HOME_TUNNEL_IP = '10.18.7' },
    @{ HOME_PORT = '0' }, @{ HOME_PORT = '65536' }, @{ HOME_PORT = 'domain' }, @{ CANARY_ZONE = '' },
    @{ NTFY_URL = '' }, @{ NTFY_TOKEN = '' }
)
foreach ($change in $bad) {
    $settings = $good.Clone()
    foreach ($key in $change.Keys) { $settings[$key] = $change[$key] }
    $run = $settings.GetEnumerator() | ForEach-Object { '-e', "$($_.Key)=$($_.Value)" }
    # it has no tunnel configuration, so it stops in any case: what matters is that it got no further than this
    $log = (docker run --rm --cap-drop ALL --cap-add NET_ADMIN @run $relayImage 2>&1) -join "`n"
    $key = @($change.Keys)[0]
    Assert-That "refuses $key '$($change[$key])'" `
        ($log -match 'Terminating container' -and $log -notmatch 'Loading the firewall') $log
}
$run = $good.GetEnumerator() | ForEach-Object { '-e', "$($_.Key)=$($_.Value)" }
$log = (docker run --rm --cap-drop ALL @run $relayImage 2>&1) -join "`n"
Assert-That 'stops before the tunnel if the firewall is not loaded' `
    ($log -match 'Loading the firewall' -and $log -match 'Terminating container' -and $log -notmatch 'Starting the tunnel') $log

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
        docker exec "check-$name" mkdir -p /data/rivendell/src
        docker cp --quiet deploy "check-${name}:/data/rivendell/src/deploy"
    }
    $images = @{ remote = $relayImage
        home = "$tunnelImage $appImage $bind caddy:2 $proxy" }
    foreach ($name in $images.Keys) {
        docker run --rm -v /var/run/docker.sock:/var/run/docker.sock --entrypoint sh $dind `
            -c "docker save $($images[$name]) | docker exec -i check-$name docker load"
        if ($LASTEXITCODE -ne 0) { throw "The images could not be copied to $name." }
    }

    # the steps in deploy/README.md, with the pretend provider in place of Hetzner
    $key = { (Invoke-In 'check-remote' "docker run --rm --entrypoint sh $relayImage -c 'k=`$(wg genkey); echo `$k; echo `$k | wg pubkey'") -split "`n" }
    $relayKey = & $key
    $homeKey = & $key
    Invoke-In 'check-home' @"
cd /data/rivendell
cp src/deploy/primary/* .
install -d -m 700 v/wg
install -m 600 src/deploy/wireguard/home.conf.example v/wg/wg-rivendell.conf
sed -i -e 's|<home-private>|$($homeKey[0])|' -e 's|<remote-public>|$($relayKey[1])|' -e 's|<remote-ipv4>|$remote|' \
    -e 's|213.239.242.238/32.*|$provider/32|' v/wg/wg-rivendell.conf
sed -i -e 's|213.239.242.238; .*193.47.99.3;|$provider;|' named.conf
mkdir -p v/keys v/data v/bind v/named
chown 1000:1000 v/data v/bind
keygen="docker run --rm --entrypoint tsig-keygen $appImage -a hmac-sha256"
`$keygen hetzner-xfr > v/keys/hetzner-xfr.key
`$keygen rndc-key > v/keys/rndc.key
chown root:1000 v/keys/*.key
chmod 640 v/keys/*.key
docker compose up -d --no-build --wait

# Caddy itself, with Authentik on port 80 and a password on port 81, and a pretend Authentik that lets a browser in if it has the right cookie
sed 's|^rivendell.example.com|:80|' src/deploy/proxy/Caddyfile-authentik > /Caddyfile
hash=`$(docker run --rm caddy:2 caddy hash-password --plaintext check-password)
sed -e 's|^rivendell.example.com|:81|' -e "s|<hash>|`$hash|" src/deploy/proxy/Caddyfile >> /Caddyfile
cat >> /Caddyfile <<'END'
:9000 {
	@user header Cookie *check-user*
	header @user X-authentik-username check
	respond 200
}
END
docker run -d --name caddy --restart unless-stopped --network rivendell --network-alias authentik -p 80:80 -p 81:81 \
    -v /Caddyfile:/etc/caddy/Caddyfile:ro caddy:2

# bfren/caddy-proxy: as in step 9, with Authentik instead, and with the password left out by mistake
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
for name in rivendell authentik mistake; do
    install -d -o 1000 -g 1000 sites/`$name.example.com.d
    echo "127.0.0.1 `$name.example.com" >> /etc/hosts
done
files=/data/rivendell/src/deploy/proxy
install -m 644 `$files/caddy-proxy.json sites/rivendell.example.com.d/10-user.json
install -m 644 `$files/caddy-proxy.json sites/mistake.example.com.d/10-user.json
install -m 644 `$files/caddy-proxy-authentik.json sites/authentik.example.com.d/10-authentik.json
docker compose up -d --wait
docker compose exec -T proxy proxy-adduser me check-password
cat > ssl/conf.json <<'END'
{ "domains": [
  { "primary": "rivendell.example.com", "upstream": "http://rivendell:8080", "auth": ["me"] },
  { "primary": "authentik.example.com", "upstream": "http://rivendell:8080" },
  { "primary": "mistake.example.com", "upstream": "http://rivendell:8080" }
] }
END
docker compose exec -T proxy proxy-regenerate
"@ | Out-Null
    Invoke-In 'check-remote' @"
cd /data/rivendell
cp src/deploy/relay/docker-compose.yml .
install -m 600 src/deploy/relay/.env.example .env
install -d -m 700 v/wg
install -m 600 src/deploy/wireguard/relay.conf.example v/wg/wg-rivendell.conf
sed -i -e 's|<remote-private>|$($relayKey[0])|' -e 's|<home-public>|$($homeKey[1])|' v/wg/wg-rivendell.conf
sed -i -e 's|^RELAY_IP=.*|RELAY_IP=$remote|' -e 's|^SECONDARIES=.*|SECONDARIES=$provider|' \
    -e 's|^CANARY_ZONE=.*|CANARY_ZONE=example.com|' -e 's|^NTFY_URL=.*|NTFY_URL=http://$provider/cgi-bin/ntfy|' \
    -e 's|^NTFY_TOKEN=.*|NTFY_TOKEN=check-token|' .env
echo CHECK_EVERY=3sec >> .env
docker compose up -d --no-build --wait
"@ | Out-Null

    Write-Host '== The app, through Caddy' -ForegroundColor Cyan
    $base = 'http://' + (docker port check-home 80/tcp | Select-Object -First 1)
    $user = @{ Cookie = 'check-user=1' }
    Wait-For 'Caddy runs' 'check-home' 'wget -qO- http://127.0.0.1/healthz 2>&1; wget -S -qO- http://127.0.0.1/ 2>&1' '401'
    $forged = Invoke-WebRequest "$base/" -Headers @{ 'X-authentik-username' = 'forged' } -SkipHttpErrorCheck
    Assert-That "a browser can't choose its user name" ($forged.StatusCode -eq 401) $forged.StatusCode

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
    $forged = Invoke-In 'check-home' "wget --no-check-certificate -S -qO- https://mistake.example.com/ 2>&1 --header 'X-Authentik-Username: forged' || true"
    Assert-That 'nobody gets in if the password is left out by mistake' ($forged -match ' 401 ' -and $forged -notmatch ' 200 ') $forged

    $elsewhere = Invoke-WebRequest "$base/providers/new" -Method Post -Body @{ name = 'x' } -Headers ($user + @{ 'Sec-Fetch-Site' = 'cross-site' }) -SkipHttpErrorCheck
    Assert-That "another site can't send a form" ($elsewhere.StatusCode -eq 403) $elsewhere.StatusCode
    function Send-Form([string] $Path, [hashtable] $Form) {
        (Invoke-WebRequest "$base$Path" -Method Post -Body $Form -Headers $user -SkipHttpErrorCheck).Content
    }
    $saved = Send-Form '/providers/new' @{
        name = 'Hetzner'; nameservers = 'ns1.example.net'; 'ns-addresses' = $provider
        'transfer-ips' = $provider; 'notify-ips' = $provider; 'tsig-key' = 'hetzner-xfr'
    }
    Assert-That 'a provider can be added' ($saved -match 'hetzner-xfr') $saved
    $saved = Send-Form '/zones/new' @{ name = 'example.com'; providers = '1' }
    Assert-That 'BIND loads a new zone' ($saved -match 'example.com' -and $saved -notmatch 'BIND has not been told yet') $saved

    Write-Host '== The provider' -ForegroundColor Cyan
    $tsig = Invoke-In 'check-home' 'cat /data/rivendell/v/keys/hetzner-xfr.key'
    $secret = [regex]::Match($tsig, 'secret "([^"]+)"').Groups[1].Value
    Invoke-In 'check-provider' @"
mkdir -p /zones /www/cgi-bin
chown named /zones
cat > /etc/bind/named.conf <<END
$tsig
options {
    directory "/zones"; pid-file none; listen-on { $provider; }; listen-on-v6 { none; };
    recursion no; dnssec-validation no; notify no;
};
zone "example.com" { type secondary; file "example.com"; primaries { $remote key "hetzner-xfr"; }; };
END
named -u named -L /tmp/named.log
cat > /www/cgi-bin/ntfy <<'END'
#!/bin/sh
echo "`$HTTP_AUTHORIZATION `$(cat)" >> /tmp/ntfy
printf 'Content-Type: text/plain\r\n\r\n'
END
chmod +x /www/cgi-bin/ntfy
httpd -p 80 -h /www
"@ | Out-Null
    Wait-For 'the provider copies the zone' 'check-provider' "dig +short @$provider SOA example.com" 'ns1.example.net'
    Send-Form '/zones/1/records/new' @{ type = 'A'; name = 'www'; data = '192.0.2.1'; ttl = '300' } | Out-Null
    # it would look by itself only after the SOA refresh time, an hour
    Wait-For 'the provider is told of a change, and copies it' 'check-provider' "dig +short @$provider www.example.com" '192.0.2.1' 30
    $log = Invoke-In 'check-provider' 'grep "received notify" /tmp/named.log'
    Assert-That "NOTIFY comes from the remote's address, with the key" ($log -match [regex]::Escape($remote) -and $log -match 'hetzner-xfr') $log

    # the app asks home directly, and the provider through the tunnel
    $end = (Get-Date).AddSeconds(90)
    do {
        Start-Sleep -Seconds 2
        $page = [Net.WebUtility]::HtmlDecode((Invoke-WebRequest "$base/" -Headers $user).Content)
        $seen = $page -match 'Home ✓' -and $page -match 'Hetzner 1/1 ✓'
    } while (-not $seen -and (Get-Date) -lt $end)
    Assert-That 'the app sees that home and the provider are up to date' $seen $page

    $axfr = "dig +tries=1 +time=3 @$remote AXFR example.com"
    $withKey = "$axfr -y hmac-sha256:hetzner-xfr:$secret"
    Assert-That 'a transfer with the key works' ((Invoke-In 'check-provider' $withKey) -match '192\.0\.2\.1')
    Assert-That 'a transfer without the key is refused' ((Invoke-In 'check-provider' "$axfr || true") -match 'Transfer failed')
    foreach ($query in $withKey, "dig +tries=1 +time=3 @$remote SOA example.com", "dig +tcp +tries=1 +time=3 @$remote SOA example.com") {
        $answer = Invoke-In 'check-stranger' "$query || true"
        Assert-That 'a stranger gets no answer' ($answer -match 'timed out|no servers could be reached' -and $answer -notmatch 'status:') $answer
    }

    Write-Host '== The firewalls' -ForegroundColor Cyan
    $relay = 'docker exec rivendell-relay-relay-1'
    $open = { param($target, $port) "nc -z -w 3 $target $port && echo open || echo closed" }
    # the check in step 12 of deploy/README.md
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

    Write-Host '== Restarts' -ForegroundColor Cyan
    $soa = "dig +short +tries=1 +time=2 @$remote SOA example.com"
    Invoke-In 'check-home' 'cd /data/rivendell && docker compose restart wg' | Out-Null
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

    Write-Host 'Deploy check passed.' -ForegroundColor Green
}
finally {
    if (-not $Keep) { Remove-All }
}

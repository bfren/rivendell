#!/usr/bin/env pwsh
<#
.SYNOPSIS
    AOT check: run the tests, build the Native AOT image on Alpine, then smoke-test the running container.

.DESCRIPTION
    Passes only if:
      - all tests pass;
      - the AOT publish produces no warnings (any warning fails the build);
      - the running app's status page reports Native AOT, the SQLite native library's version, and dig's;
      - the image has the certificates that sending an alert needs, and the app can be run to send a test alert;
      - the app runs as www, which can open the folder that rndc's key is mounted in, and the health check passes;
      - the status page (a Merlin template in its layout) renders, and an ID in a path is read as a whole number;
      - the backups page says how long backups are kept, as the setting has it;
      - a request without the proxy's header is refused, and so is a form sent by another site, but not by our own page;
      - a zone can be added, checked and imported, which runs named-checkzone and named-compilezone;
      - BIND, running as named in www's group, can sign a zone, and the app can then remove it and BIND's files;
      - the image has no debug symbols or documentation files, and requests are not logged;
      - a stack trace has file names and line numbers.

.EXAMPLE
    ./scripts/aot-check.ps1
    ./scripts/aot-check.ps1 -Platform linux/arm64   # best run on an arm64 machine (e.g. the Pi); emulated builds are slow
#>
param(
    [ValidateSet('linux/amd64', 'linux/arm64')]
    [string] $Platform = 'linux/amd64',

    [int] $Port = 8080
)

$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

# On Windows without Docker Desktop, use the Docker engine in the default WSL distribution.
if (-not (Get-Command docker -ErrorAction SilentlyContinue) -and (Get-Command wsl -ErrorAction SilentlyContinue)) {
    function docker { $input | wsl --exec docker @args } # --exec, so that no shell reads the arguments
}

Write-Host '== Tests' -ForegroundColor Cyan
dotnet test --solution Rivendell.slnx --configuration Debug # the solution leaves the tests out of Release builds
if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }

Write-Host "== AOT build ($Platform)" -ForegroundColor Cyan
$tag = 'rivendell:aot-check'
docker build --platform $Platform -t $tag .
if ($LASTEXITCODE -ne 0) { throw 'AOT publish failed - check the build output for AOT/trim warnings.' }

Write-Host '== Smoke test' -ForegroundColor Cyan
$name = 'rivendell-aot-check'
$secret = 'aot-check-' * 4 # what the proxy sends, which the app doesn't start without
docker run -d --rm --platform $Platform --name $name -p "127.0.0.1:${Port}:8080" -e "Rivendell__ProxySecret=$secret" `
    -e 'Rivendell__BackupKeepFor=2wk' $tag | Out-Null
try {
    $base = "http://127.0.0.1:$Port"
    $user = @{ 'X-authentik-username' = 'aot-check'; 'X-Rivendell-Secret' = $secret } # what the proxy adds
    $ready = $false
    foreach ($i in 1..20) {
        try { Invoke-WebRequest "$base/healthz" | Out-Null; $ready = $true; break } catch { Start-Sleep -Milliseconds 500 }
    }
    if (-not $ready) { docker logs $name; throw 'App did not start.' }

    # the status page, a Merlin template in its layout, says what the app is built with under Technical details
    $page = (Invoke-WebRequest "$base/status" -Headers $user).Content
    if ($page -notmatch '<title>Status \| Rivendell</title>') { throw 'Status page did not render with its layout.' }
    [regex]::Matches($page, '<th>(Runtime|Native AOT|SQLite|dig)</th><td>([^<]*)</td>') |
        ForEach-Object { Write-Host "$($_.Groups[1].Value): $($_.Groups[2].Value)" }
    if ($page -notmatch '<th>Native AOT</th><td>yes</td>') { throw 'App is not running as Native AOT.' }
    if ($page -notmatch '<th>SQLite</th><td>[0-9.]+</td>') { throw 'SQLite native library did not load.' }
    if ($page -notmatch '<th>dig</th><td>DiG [0-9.]+') { throw 'dig could not be run.' }

    # .env has this as Nushell writes it, and the service's start script makes it into what the app can read (#287)
    $page = (Invoke-WebRequest "$base/backups" -Headers $user).Content
    if ($page -notmatch 'kept for <strong>14 days</strong>') { throw 'The backups page does not say how long backups are kept.' }

    docker exec $name pgrep -u www Rivendell.Web
    if ($LASTEXITCODE -ne 0) { throw 'The app is not running as www.' }
    docker exec $name s6-setuidgid www test -x /etc/bind
    if ($LASTEXITCODE -ne 0) { throw "www can't open /etc/bind, so rndc can't read its key." }
    docker exec $name bf-healthcheck
    if ($LASTEXITCODE -ne 0) { throw 'The health check failed.' }

    # nothing else in the image needs them, so only alerts would fail (#123)
    docker exec $name test -s /etc/ssl/certs/ca-certificates.crt
    if ($LASTEXITCODE -ne 0) { throw 'There are no CA certificates, so alerts could not be sent over HTTPS.' }

    $test = docker exec $name /app/Rivendell.Web test-alert
    if ($test -ne 'unset') { throw "Expected 'unset' from a test alert with nowhere to send it, got: $test" }

    docker exec $name named-checkzone -v
    if ($LASTEXITCODE -ne 0) { throw 'named-checkzone could not be run.' }

    # the publisher writes zones.conf at start-up, but only once named-checkconf has passed it
    docker exec $name test -f /var/lib/rivendell/bind/zones.conf
    if ($LASTEXITCODE -ne 0) { docker logs $name; throw 'The publisher did not write zones.conf.' }

    # then it runs rndc, which fails because there is no BIND here: this is rndc's own message, so rndc ran
    $log = (docker logs $name 2>&1) -join [Environment]::NewLine
    if ($log -notmatch 'rndc failed: rndc:') { Write-Host $log; throw 'The publisher did not run rndc.' }

    # the health check asks every 30 seconds, so logging each request would hide the rest (#29)
    if ($log -match 'Request starting') { throw 'Requests are logged.' }

    $unused = docker exec $name find /app -name '*.dbg' -o -name '*.pdb' -o -name '*.xml'
    if ($LASTEXITCODE -ne 0) { throw 'The files in /app could not be listed.' }
    if ($unused) { throw "The image has files that the app doesn't need: $($unused -join ', ')" }

    # without the proxy's secret the app stops with an exception, which should say where it was thrown (#281)
    $trace = (docker run --rm --platform $Platform --entrypoint /app/Rivendell.Web $tag 2>&1) -join [Environment]::NewLine
    if ($trace -notmatch 'Config\.cs:line \d+') { Write-Host $trace; throw 'A stack trace has no line numbers.' }

    # an ID is read from the path as a whole number: the app looks for zone 7, and anything else matches no route
    $browser = $user + @{ Accept = 'text/html' } # so the reason is in a page, as text
    $missing = Invoke-WebRequest "$base/zones/7" -Headers $browser -SkipHttpErrorCheck
    if ($missing.StatusCode -ne 404 -or $missing.Content -notmatch 'There is no zone with ID 7') { throw "Expected a 404 that names zone 7, got $($missing.StatusCode)." }
    $bad = Invoke-WebRequest "$base/zones/nope" -Headers $browser -SkipHttpErrorCheck
    if ($bad.StatusCode -ne 404 -or $bad.Content -match 'There is no zone') { throw "Expected a 404 from no route for an ID that isn't a number, got $($bad.StatusCode)." }

    $stranger = Invoke-WebRequest "$base/" -SkipHttpErrorCheck
    if ($stranger.StatusCode -ne 401) { throw "Expected 401 without the proxy's header, got $($stranger.StatusCode)." }
    $forged = Invoke-WebRequest "$base/" -Headers @{ 'X-authentik-username' = 'forged' } -SkipHttpErrorCheck
    if ($forged.StatusCode -ne 401) { throw "Expected 401 without the proxy's secret, got $($forged.StatusCode)." }

    # a browser says which site a form was sent from
    $headers = $user + @{ 'Sec-Fetch-Site' = 'same-origin' }
    $elsewhere = $user + @{ 'Sec-Fetch-Site' = 'cross-site' }
    $form = @{ kind = 'Other'; name = 'Smoke test'; nameservers = 'ns1.example.net' }
    $forged = Invoke-WebRequest "$base/providers/new" -Method Post -Body $form -Headers $elsewhere -SkipHttpErrorCheck
    if ($forged.StatusCode -ne 403) { throw "Expected 403 for a form from another site, got $($forged.StatusCode)." }
    $saved = Invoke-WebRequest "$base/providers/new" -Method Post -Body $form -Headers $headers
    if ($saved.Content -notmatch 'Smoke test') { throw 'The provider was not saved.' }

    # the checker refuses nothing here, so this fails only if it can't be run or BIND's folder can't be written to
    $form = @{ name = 'example.com'; providers = '1' }
    $zone = Invoke-WebRequest "$base/zones/new" -Method Post -Body $form -Headers $headers
    if ($zone.Content -notmatch 'BIND has not been told yet') { throw 'The zone was not saved, or is not shown as pending.' }
    $check = Invoke-WebRequest "$base/zones/1/check" -Headers $user
    if ($check.Content -notmatch 'BIND accepts this zone') { throw 'The zone could not be checked.' }

    # shown first, and saved only when the same thing is sent again with 'save' and the records that are ticked
    $form = @{ name = 'example.org'; providers = '1'; text = "@ 3600 IN SOA ns. host. 2021091238 3600 1800 1209600 3600`n@ 3600 IN NS ns.`nwww 900 IN A 192.0.2.1" }
    $preview = Invoke-WebRequest "$base/zones/import" -Method Post -Body $form -Headers $headers
    if ($preview.Content -notmatch 'Preview of example.org' -or $preview.Content -notmatch '192.0.2.1') { throw 'The import was not previewed.' }
    if ((Invoke-WebRequest "$base/" -Headers $user).Content -match 'example.org') { throw 'The preview was saved.' }
    $ticked = [regex]::Match($preview.Content, 'name="records" value="([^"]+)"').Groups[1].Value
    $imported = Invoke-WebRequest "$base/zones/import" -Method Post -Body ($form + @{ save = 'yes'; records = $ticked }) -Headers $headers
    if ($imported.Content -notmatch 'BIND has not been told yet' -or $imported.Content -notmatch '192.0.2.1') { throw 'The zone was not imported.' }

    # BIND as it runs beside the app: as named, in the group of the app's user (#28). It writes nothing for a zone that
    # isn't signed, and the app can't sign one yet, so this signs the app's file with a zone block of its own
    $bind = '/var/lib/rivendell/bind'
    @"
set -e
addgroup named www
rndc-confgen -a
chown root:www /etc/bind/rndc.key
chmod 640 /etc/bind/rndc.key
cat > /etc/bind/named.conf <<END
include "/etc/bind/rndc.key";
controls { inet 127.0.0.1 port 953 allow { 127.0.0.1; } keys { "rndc-key"; }; };
options {
    directory "/var/bind"; pid-file "/tmp/named.pid"; listen-on port 5353 { 127.0.0.1; }; listen-on-v6 { none; };
    recursion no; dnssec-validation no; notify no;
};
dnssec-policy "rivendell" { keys { csk lifetime unlimited algorithm ecdsap256sha256; }; };
zone "example.com" {
    type primary; file "$bind/zones/example.com.db"; inline-signing yes; dnssec-policy "rivendell";
};
END
named -u named -c /etc/bind/named.conf -L /tmp/named.log
for i in `$(seq 50); do test -e $bind/zones/example.com.db.signed.jnl && exit 0; sleep 0.1; done
cat /tmp/named.log
exit 1
"@ | docker exec -i $name sh
    if ($LASTEXITCODE -ne 0) { throw 'BIND could not sign a zone.' }

    # but it can't edit the app's files, or replace zones.conf
    foreach ($path in $bind, "$bind/zones.conf", "$bind/zones/example.com.db") {
        docker exec $name s6-setuidgid named test ! -w $path
        if ($LASTEXITCODE -ne 0) { throw "BIND can write to $path." }
    }

    $form = @{ gone = 'yes' }
    Invoke-WebRequest "$base/zones/1/remove" -Method Post -Body $form -Headers $headers | Out-Null
    $files = (docker exec $name ls "$bind/zones") -join ' '
    if ($files -match 'example\.com' -or $files -notmatch 'example\.org') { throw "Expected only the files of example.org, got: $files" }

    Write-Host "AOT check passed for $Platform." -ForegroundColor Green
}
finally {
    docker stop $name | Out-Null
}

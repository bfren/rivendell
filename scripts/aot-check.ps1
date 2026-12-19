#!/usr/bin/env pwsh
<#
.SYNOPSIS
    AOT check: run the tests, build the Native AOT image on Alpine, then smoke-test the running container.

.DESCRIPTION
    Passes only if:
      - all tests pass;
      - the AOT publish produces no warnings (any warning fails the build);
      - the running app reports Native AOT, loads the SQLite native library, and can run dig;
      - the status page (RazorSlices + layout) and typed query parsing respond.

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
    function docker { wsl -- docker @args }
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
docker run -d --rm --platform $Platform --name $name -p "127.0.0.1:${Port}:8080" $tag | Out-Null
try {
    $base = "http://127.0.0.1:$Port"
    $ready = $false
    foreach ($i in 1..20) {
        try { Invoke-WebRequest "$base/healthz" | Out-Null; $ready = $true; break } catch { Start-Sleep -Milliseconds 500 }
    }
    if (-not $ready) { docker logs $name; throw 'App did not start.' }

    $aot = (Invoke-WebRequest "$base/aot").Content
    Write-Host $aot
    if ($aot -notmatch 'aot=yes') { throw 'App is not running as Native AOT.' }
    if ($aot -match 'sqlite=unavailable') { throw 'SQLite native library did not load.' }
    if ($aot -match 'dig=unavailable') { throw 'dig could not be run.' }

    docker exec $name named-checkzone -v
    if ($LASTEXITCODE -ne 0) { throw 'named-checkzone could not be run.' }

    # the publisher writes zones.conf at start-up, but only once named-checkconf has passed it
    docker exec $name test -f /var/lib/rivendell/bind/zones.conf
    if ($LASTEXITCODE -ne 0) { docker logs $name; throw 'The publisher did not write zones.conf.' }

    # then it runs rndc, which fails because there is no BIND here: this is rndc's own message, so rndc ran
    $log = (docker logs $name 2>&1) -join [Environment]::NewLine
    if ($log -notmatch 'rndc failed: rndc:') { Write-Host $log; throw 'The publisher did not run rndc.' }

    $next = (Invoke-WebRequest "$base/serial/next?current=2026121901").Content
    Write-Host "next serial after 2026121901: $next"

    $page = Invoke-WebRequest "$base/"
    if ($page.Content -notmatch '<title>Rivendell</title>') { throw 'Status page did not render with its layout.' }

    $bad = Invoke-WebRequest "$base/serial/next?current=nope" -SkipHttpErrorCheck
    if ($bad.StatusCode -ne 400) { throw "Expected 400 for invalid input, got $($bad.StatusCode)." }

    Write-Host "AOT check passed for $Platform." -ForegroundColor Green
}
finally {
    docker stop $name | Out-Null
}

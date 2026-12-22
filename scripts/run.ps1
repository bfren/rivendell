#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Run the app locally, without the proxy, in a container that has BIND's tools.

.DESCRIPTION
    Leave it running, and run it again in another terminal after a change: it then publishes the app and restarts it.
    The data is kept in Docker volumes between runs.

    This is a normal build, not Native AOT, so that it is quick. Run scripts/aot-check.ps1 before merging.

.EXAMPLE
    ./scripts/run.ps1
    ./scripts/run.ps1 -User someone -Port 8100
#>
param([int] $Port = 8099, [string] $User = 'dev')

$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

$name = 'rivendell-dev'
$artifacts = Join-Path $PWD 'bin/dev' # apart from the IDE's output, which is restored for Native AOT
$app = Join-Path $artifacts 'publish/Rivendell.Web/debug'

# On Windows without Docker Desktop, use the Docker engine in the default WSL distribution.
$mount = $app
if (-not (Get-Command docker -ErrorAction SilentlyContinue) -and (Get-Command wsl -ErrorAction SilentlyContinue)) {
    function docker { wsl --exec docker @args } # --exec, so that no shell reads the arguments
    $mount = wsl --exec wslpath -a $app.Replace('\', '/')
}

Write-Host '== Publishing the app' -ForegroundColor Cyan
dotnet publish src/Rivendell.Web -c Debug -p:PublishAot=false --artifacts-path $artifacts --nologo
if ($LASTEXITCODE -ne 0) { throw 'The app could not be published.' }

docker container inspect $name *> $null # it is removed when it stops, so if it exists it is running
if ($LASTEXITCODE -eq 0) {
    Write-Host '== Restarting the app' -ForegroundColor Cyan
    docker exec $name aspnet-restart
    if ($LASTEXITCODE -ne 0) { throw 'The app could not be restarted.' }
    return
}

Write-Host '== Building the image' -ForegroundColor Cyan
docker build -t $name -f Dockerfile.dev .
if ($LASTEXITCODE -ne 0) { throw 'The image could not be built.' }

Write-Host "== Running at http://127.0.0.1:$Port (Ctrl+C to stop)" -ForegroundColor Cyan
# not -i: Docker would send Ctrl+C in as a keystroke, which s6 never sees, and not as a signal (#49)
docker run --rm -t --name $name -p "127.0.0.1:${Port}:5000" `
    -e "Rivendell__DevUser=$User" -e Rivendell__PrimaryAddress=192.0.2.1 `
    -v "${mount}:/app/live" `
    -v rivendell-dev-data:/data -v rivendell-dev-bind:/var/lib/rivendell/bind `
    $name

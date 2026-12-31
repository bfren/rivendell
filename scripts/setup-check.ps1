#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Setup check: test the setup image and './rv' by themselves, with a pretend Docker.

.DESCRIPTION
    This is the quick part of the deploy check (#238). Each group of tests runs in a new container of the setup image,
    where 'docker' is a script that runs setup.nu and gives made-up answers for everything else. So it shows what rv does
    with an answer, and deploy-check.ps1 shows that Docker, WireGuard and BIND do give such answers.
    It goes on after a failure, and lists them all at the end.

.EXAMPLE
    ./scripts/setup-check.ps1
    ./scripts/setup-check.ps1 -NoBuild   # use the image that is there
#>
param([switch] $NoBuild)

$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

# On Windows without Docker Desktop, use the Docker engine in the default WSL distribution.
if (-not (Get-Command docker -ErrorAction SilentlyContinue) -and (Get-Command wsl -ErrorAction SilentlyContinue)) {
    function docker { $input | wsl --exec docker @args } # --exec, so that no shell reads the arguments
}

$version = (Get-Content Version -Raw).Trim()
$image = "quay.io/bfren/rivendell-setup:$version"
$remote = '198.51.100.10'
$failures = [Collections.Generic.List[string]]::new()

if (-not $NoBuild) {
    Write-Host '== Image' -ForegroundColor Cyan
    docker build --quiet -t $image -f deploy/setup/Dockerfile .
    if ($LASTEXITCODE -ne 0) { throw 'The setup image could not be built.' }
}

# What every group starts with. A file in /tmp/fake is what the pretend Docker answers in place of what a machine that
# works would, and /tmp/calls has each command that it was given
$prepare = @'
mkdir -p /rivendell /tmp/fake /tmp/bin
cat > /tmp/bin/docker <<'END'
#!/bin/sh
echo "$*" >> /tmp/calls
answer() { cat "/tmp/fake/$1" 2> /dev/null || echo "$2"; }
case "$1" in
    run)
        while [ $# -gt 0 ]; do
            case "$1" in
                -e) export "$2"; shift ;;
                quay.io/*) shift; break ;;
            esac
            shift
        done
        exec nu /setup/setup.nu "$@" ;;
    image) case "$3" in *:99.9.9) exit 1 ;; esac; exit 0 ;;
    pull) read -r reply; echo "manifest unknown, answer: [$reply]"; exit 1 ;;
esac
shift # compose
case "$*" in
    "exec "*) if [ -e /tmp/fake/broken ]; then echo "no such luck" >&2; exit 1; fi ;;
esac
case "$*" in
    "ps --all --quiet") echo 0123456789ab ;;
    "ps --all "*) answer states "$(printf '%s running healthy\n' wg app bind backup relay)" ;;
    "ps "*) echo "Up 3 hours" ;;
    *" wg show "*) answer handshake "peer $(date +%s)" ;;
    *version.bind) echo '"9.20"' ;;
    *test-alert) answer test sent ;;
    *"GET /version"*) answer http "$(printf 'HTTP/1.1 200 OK\r\n\r\n%s' "$VERSION")" ;;
    "logs "*) cat /tmp/fake/log 2> /dev/null || true ;;
    stop | "up "*) echo " Container rivendell-app-1 $1" >&2 ;;
esac
END
chmod +x /tmp/bin/docker
PATH=/tmp/bin:$PATH
setup="nu /setup/setup.nu"
key=$(wg genkey | wg pubkey)
topic="--ntfy-url https://ntfy.invalid/x --ntfy-token tk"
cd /rivendell

'@

# On Windows, PowerShell ends what it pipes with CRLF, so the script ends with a comment for the CR to be part of.
function Format-Script([string] $Script) { $Script.ReplaceLineEndings("`n") + "`n#" }

# Run a script in a new container of the setup image, and return what it writes after each line '== name', by that name.
# The shell reads the script from its input, so a command that reads its own needs < /dev/null, or it takes the rest.
function Invoke-Setup([string] $Script) {
    $output = Format-Script ($prepare + $Script) |
        docker run --rm -i -e "VERSION=$version" -e "REMOTE=$remote" --entrypoint sh $image -e 2>&1
    $code = $LASTEXITCODE
    $parts = @{}
    $name = ''
    foreach ($line in $output) {
        if ("$line" -match '^== (.+)$') { $name = $Matches[1] }
        else { $parts[$name] += "$line`n" }
    }
    Assert-That 'the script ran to its end' ($code -eq 0) ($output -join "`n")
    $parts
}

function Assert-That([string] $What, [bool] $Ok, [string] $Detail = '') {
    if ($Ok) { Write-Host "ok: $What"; return }
    Write-Host "FAILED: $What" -ForegroundColor Red
    Write-Host $Detail
    $failures.Add($What)
}

Write-Host '== Making the files' -ForegroundColor Cyan
$told = Invoke-Setup @'
echo '== empty'
$setup upgrade 2>&1 < /dev/null || echo refused
ls -A | wc -l
echo '== topic'
$setup home --remote-key "$key" --remote-ip "$REMOTE" > /dev/null < /dev/null
$setup alerts --ntfy-url http://ntfy.invalid/x --ntfy-token tk 2>&1 < /dev/null || echo refused
grep '^NTFY_' .env
echo '== allowed'
sed -i 's/^NTFY_ALLOW_HTTP=.*/NTFY_ALLOW_HTTP=true/' .env
$setup alerts --ntfy-url http://ntfy.invalid/x --ntfy-token tk 2>&1 < /dev/null
grep '^NTFY_' .env
'@
Assert-That 'in the wrong folder, it says so and makes nothing' `
    ($told.empty -match "aren't in this folder" -and $told.empty -match '(?m)^refused$' -and $told.empty -match '(?m)^\s*0$') $told.empty
Assert-That 'no topic is taken over plain http until that is allowed' `
    ($told.topic -match 'is not right for: The ntfy topic' -and $told.topic -match '(?m)^refused$' -and
    $told.topic -match '(?m)^NTFY_URL=$' -and $told.topic -match '(?m)^NTFY_ALLOW_HTTP=false$') $told.topic
Assert-That 'and then it is' ($told.allowed -match '(?m)^NTFY_URL=http://ntfy.invalid/x$') $told.allowed

Write-Host '== Files from 0.2.0' -ForegroundColor Cyan
# WireGuard takes a name for the remote, and then only docker-compose.yml had its address until 0.2.0 (#69). These are
# as 0.2.0 made them, with a .env of someone's own (#88)
$told = Invoke-Setup @'
$setup home --remote-key "$key" --remote-ip "$REMOTE" > /dev/null < /dev/null
sed -i 's/^\( *Endpoint *= *\)[0-9.]*:/\1remote.example.com:/' v/wg/wg-rivendell.conf
sed -i -e 's/${RIVENDELL_VERSION[^}]*}/0.2.0/' -e 's/${BF_BIND_VERSION[^}]*}/1.1/' -e "s/\${REMOTE_IP[^}]*}/$REMOTE/" \
    docker-compose.yml
printf 'MINE=1\nNTFY_URL=\nNTFY_TOKEN=\nRIVENDELL_VERSION=0.0.1' > .env
chmod 644 .env
echo '== upgrade'
$setup upgrade 2>&1 < /dev/null
echo '== files'
grep -h '=\|^ *Endpoint' .env v/wg/wg-rivendell.conf | grep -v Key
stat -c 'mode %a' .env
'@
$files = $told.files
Assert-That "upgrade keeps the remote's address when the tunnel has its name" `
    ($files -match "REMOTE_IP=$([regex]::Escape($remote))" -and $files -match 'remote.example.com:51820') $files
Assert-That 'and puts the versions in .env, and leaves the rest of it alone' `
    ($files -match 'MINE=1' -and $files -match 'RIVENDELL_ROLE=home' -and
    $files -match "RIVENDELL_VERSION=$([regex]::Escape($version))\s" -and $files -notmatch '0\.0\.1') $files
Assert-That 'and leaves nothing to fill in' ($told.upgrade -match 'The files are ready' -and $told.upgrade -notmatch 'Fill in') $told.upgrade
Assert-That 'and puts a new setting beside those that it belongs with' ($files -match 'NTFY_TOKEN=\s+NTFY_ALLOW_HTTP=false') $files
Assert-That "and makes the proxy's secret, and says that the proxy needs it" `
    ($files -match 'PROXY_SECRET=[0-9A-F]{64}\s' -and $told.upgrade -match 'until your proxy has its new secret') $files
# 0.2.0's could be read by anyone, and now it has a token in it (#123)
Assert-That 'and nobody else can read the settings' ($files -match 'mode 600') $files

Write-Host "== What check finds in home's files" -ForegroundColor Cyan
$told = Invoke-Setup @'
echo '== quiet'
$setup home --remote-key "$key" --remote-ip "$REMOTE" 2>&1 < /dev/null
$setup check 2>&1 < /dev/null
echo '== moved'
sed -i 's/^\( *Endpoint *= *\).*:/\1198.51.100.99:/' v/wg/wg-rivendell.conf
echo '// lost.example has no secret for its key lost-key' >> v/bind/zones.conf
$setup check 2>&1 < /dev/null
$setup home 2>&1 < /dev/null
grep REMOTE_IP= .env
echo '== half'
sed -i '/^ *Endpoint/d' v/wg/wg-rivendell.conf
sed -i 's|^NTFY_URL=.*|NTFY_URL=http://ntfy.invalid/x|' .env
$setup check 2>&1 < /dev/null
echo '== plain'
sed -i 's|^NTFY_TOKEN=.*|NTFY_TOKEN=x|' .env
$setup check 2>&1 < /dev/null
$setup backup 2>&1 < /dev/null || echo 'backup refused'
ls v/backup 2> /dev/null | grep -q . || echo 'no backups'
echo '# mine' >> docker-compose.yml
$setup upgrade 2>&1 < /dev/null || echo 'upgrade refused'
tail -n 1 docker-compose.yml
sed -i '/^# mine/d' docker-compose.yml
echo '== provider'
$setup provider hurricane 2>&1 < /dev/null || echo refused
echo '== allowed'
echo 'NTFY_ALLOW_HTTP="true" # by hand' >> .env
$setup check 2>&1 < /dev/null
'@
Assert-That 'home refuses to let a provider in, and names the remote first' `
    ($told.provider -match '(?m)^\W*This command is only for the remote\.' -and $told.provider -match 'refused') $told.provider
Assert-That 'home can be set up with nowhere to send alerts' ($told.quiet -match 'This machine will send no alerts') $told.quiet
Assert-That 'and check says so, but not as a warning' `
    ($told.quiet -match 'ok:      the files are right' -and $told.quiet -match '(?m)^note:    no alerts are set up' -and
    $told.quiet -notmatch 'warning:') $told.quiet
Assert-That 'check finds that the remote has a new address' ($told.moved -match 'but the tunnel goes to 198.51.100.99') $told.moved
# the tunnel's settings are read only when wg starts, and 'up' doesn't restart it for them (#232)
Assert-That 'and says to restart the tunnel, which takes the new address only then' ($told.moved -match 'docker compose restart wg') $told.moved
Assert-That 'and a zone that has lost its key' ($told.moved -match 'lost.example has lost the secret of its key lost-key') $told.moved
Assert-That 'home takes the new address' ($told.moved -match 'REMOTE_IP=198.51.100.99') $told.moved
Assert-That 'check finds settings with no address for the remote' ($told.half -match 'wg-rivendell.conf has no Endpoint') $told.half
Assert-That 'and a topic with no token' ($told.half -match 'PROBLEM: NTFY_TOKEN in .env is empty') $told.half
# the app wouldn't start, so an upgrade must stop while the old version can still be started again (#153)
Assert-That 'and a topic over plain http, and says both ways out' `
    ($told.plain -match 'PROBLEM: NTFY_URL in .env is not an https address' -and $told.plain -match './rv alerts' -and
    $told.plain -match 'NTFY_ALLOW_HTTP=true' -and $told.plain -notmatch 'ntfy.invalid') $told.plain
Assert-That 'which stops an upgrade before it backs anything up' `
    ($told.plain -match 'Nothing has been backed up or changed' -and $told.plain -match 'backup refused' -and $told.plain -match 'no backups') $told.plain
# run by hand, 'upgrade' comes before rv's backup, and rv would then start a version that doesn't start
Assert-That 'and before it replaces a file when it is run by hand' `
    ($told.plain -match 'Nothing has been changed\.' -and $told.plain -match 'upgrade refused' -and $told.plain -match '(?m)^# mine$' -and
    $told.plain -notmatch 'Replaced') $told.plain
Assert-That 'but not once it is allowed, even by hand, which check notes' `
    ($told.allowed -notmatch 'not an https address' -and $told.allowed -match '(?m)^note:    NTFY_ALLOW_HTTP is on') $told.allowed

Write-Host "== What check finds in the remote's files" -ForegroundColor Cyan
$told = Invoke-Setup @'
own=$(ip -4 -o addr show eth0 | sed 's|.*inet \([0-9.]*\).*|\1|')
echo '== quiet'
$setup remote --home-key "$key" --own-ip "$own" 2>&1 < /dev/null
$setup check 2>&1 < /dev/null
echo '== provider'
$setup provider 192.0.2.7 2>&1 < /dev/null
echo '== half'
sed -i 's/^NTFY_TOKEN=/NTFY_TOKEN=x/' .env
$setup check 2>&1 < /dev/null
echo '== plain'
sed -i -e 's|^NTFY_URL=.*|NTFY_URL=HTTP://ntfy.invalid/x|' -e 's/^NTFY_ALLOW_HTTP=.*/NTFY_ALLOW_HTTP=1/' .env
$setup check 2>&1 < /dev/null
$setup backup 2>&1 < /dev/null || echo 'backup refused'
ls v/backup 2> /dev/null | grep -q . || echo 'no backups'
echo '# mine' >> docker-compose.yml
$setup upgrade 2>&1 < /dev/null || echo 'upgrade refused'
tail -n 1 docker-compose.yml
echo '== quoted'
sed -i -e 's|^NTFY_URL=.*|NTFY_URL="https://ntfy.invalid/x" # mine|' -e "s|^NTFY_TOKEN=.*|NTFY_TOKEN='tk\$abc'|" .env
md5sum .env
$setup remote 2>&1 < /dev/null
md5sum .env
grep '^NTFY_TOKEN' .env
$setup check 2>&1 < /dev/null
echo '== secondaries'
sed -i 's/^SECONDARIES=.*/SECONDARIES="192.0.2.8,192.0.2.9"/' .env
$setup provider 192.0.2.7 2>&1 < /dev/null
grep '^SECONDARIES' .env
sed -i 's/^SECONDARIES=.*/SECONDARIES=""/' .env
$setup check 2>&1 < /dev/null
echo '== lost'
rm v/wg/wg-rivendell.conf
$setup check 2>&1 < /dev/null || echo failed
'@
Assert-That 'a provider is added inside the quotes of others, and none in them is a problem' `
    ($told.secondaries -match '(?m)^SECONDARIES=192\.0\.2\.8,192\.0\.2\.9,192\.0\.2\.7$' -and
    $told.secondaries -match 'PROBLEM: SECONDARIES in .env is empty') $told.secondaries
Assert-That "check says that the tunnel's settings are missing" `
    ($told.lost -match 'PROBLEM: v/wg/wg-rivendell.conf is missing' -and $told.lost -notmatch '(?m)^failed$') $told.lost
Assert-That 'the remote lets a provider in, and says that the cloud firewall may need it too' `
    ($told.provider -match 'lets these in: .*, 192\.0\.2\.7\s+If your cloud provider''s firewall limits') $told.provider
Assert-That 'the remote can be set up with nowhere to send alerts' `
    ($told.quiet -match 'This machine will send no alerts' -and $told.quiet -match 'ok:      the files are right' -and
    $told.quiet -match '(?m)^note:    no alerts are set up' -and $told.quiet -notmatch 'warning:') $told.quiet
Assert-That 'but not with a token and no topic' ($told.half -match 'PROBLEM: NTFY_URL in .env is empty') $told.half
Assert-That 'the remote finds a topic over plain http too, which stops an upgrade' `
    ($told.plain -match 'PROBLEM: NTFY_URL in .env is not an https address' -and $told.plain -match 'Nothing has been backed up or changed' -and
    $told.plain -match 'backup refused' -and $told.plain -match 'no backups' -and $told.plain -notmatch 'note:    NTFY_ALLOW_HTTP') $told.plain
Assert-That 'also when it is run by hand' `
    ($told.plain -match 'Nothing has been changed\.' -and $told.plain -match 'upgrade refused' -and $told.plain -match '(?m)^# mine$' -and
    $told.plain -notmatch 'Replaced') $told.plain
# Compose takes the quotes off, and without them it would read the $ in the token as its own
$sums = [regex]::Matches($told.quoted, '(?m)^[0-9a-f]{32}') | ForEach-Object Value
Assert-That 'a topic and token that were quoted by hand are kept as they are, and read as Compose reads them' `
    ($sums.Count -eq 2 -and $sums[0] -eq $sums[1] -and $told.quoted -match "(?m)^NTFY_TOKEN='tk\`$abc'$" -and
    $told.quoted -notmatch 'PROBLEM: NTFY') $told.quoted

Write-Host '== What check says about what is running' -ForegroundColor Cyan
$told = Invoke-Setup @'
$setup home --remote-key "$key" --remote-ip "$REMOTE" > /dev/null < /dev/null
echo '== fine'
./rv check 2>&1 < /dev/null
echo '== stray'
cp -p v/keys/rndc.key copy.key
./rv check 2>&1 < /dev/null
rm copy.key
echo '== blind'
touch /tmp/fake/broken
./rv check 2>&1 < /dev/null || echo "ended with $?"
rm /tmp/fake/broken
echo '== stopped'
printf '%s\n' 'wg running healthy' 'app exited ' 'bind running healthy' 'backup running ' > /tmp/fake/states
./rv check 2>&1 < /dev/null || echo "ended with $?"
rm /tmp/fake/states
echo '== down'
echo "peer $(($(date +%s) - 1000))" > /tmp/fake/handshake
./rv check 2>&1 < /dev/null || echo "ended with $?"
rm /tmp/fake/handshake
echo '== escapes'
# this image's shell doesn't do as dash does, where echo reads \0 and a number as a byte, so this makes it
sed '2i echo() { printf "%b\\n" "$*"; }' rv > dash
echo '31-Dec-2026 17:42:33.685 client @0x1 192.0.2.1#53: request has invalid signature: TSIG \0033[2JEVIL: tsig verify failure (BADKEY)' > /tmp/fake/log
sh dash check 2>&1 < /dev/null || echo "ended with $?"
rm dash /tmp/fake/log
echo '== unknown'
: > /tmp/calls
./rv bakcup 2>&1 < /dev/null || echo "ended with $?"
echo '== help'
for command in provider alerts; do ./rv $command --help 2>&1 < /dev/null; done
./rv 2>&1 < /dev/null
cat /tmp/calls
echo '== zone'
sed -i 's|^BF_TZ=.*|BF_TZ="Asia/Tokyo" # mine|' .env
./rv backup > /dev/null 2>&1 < /dev/null
cat /tmp/calls
'@
# whoever controls the remote chooses the name, and could hide what check says (#291)
Assert-That "check prints a key's name from BIND's log as it is there" `
    ($told.escapes -notmatch "`e" -and $told.escapes -match 'the key name \\0033\[2JEVIL') $told.escapes
Assert-That 'a command that is not there fails' `
    ($told.unknown -match 'There is no command bakcup' -and $told.unknown -match 'ended with 1') $told.unknown
Assert-That 'asking for help only shows it' ($told.help -match 'ntfy-url' -and $told.help -match 'ADDRESS' -and $told.help -notmatch 'compose up') $told.help
Assert-That 'the time zone is read without its quotes' ($told.zone -match 'TZ=Asia/Tokyo ') $told.zone
Assert-That 'check finds nothing wrong with a machine that works' ($told.fine -match '(?m)^Everything here works\.$') $told.fine
Assert-That 'check warns of a key that is in the wrong place' ($told.stray -match 'warning: copy.key is a key outside v/keys') $told.stray
Assert-That 'which does not stop it from saying that it works' ($told.stray -match 'Everything here works, with 1 warning') $told.stray
# it must never report a fault because it couldn't look, or looked in the wrong place (#88)
Assert-That "check says that it couldn't look at the tunnel, and why" `
    ($told.blind -match "unknown: The tunnel couldn't be checked" -and $told.blind -match 'no such luck' -and $told.blind -match 'ended with 1') $told.blind
Assert-That 'and not that it is down' ($told.blind -notmatch "isn't answering|Nothing has arrived") $told.blind
Assert-That 'check finds a container that has stopped' ($told.stopped -match 'PROBLEM: app is exited' -and $told.stopped -match 'ended with 1') $told.stopped
Assert-That 'check says that the remote is not answering' ($told.down -match "PROBLEM: The remote isn't answering") $told.down

# rv and setup.nu each read .env, and a value that only one of them takes can stop an upgrade halfway, or a restore (#291)
foreach ($machine in 'home', 'remote') {
    $told = Invoke-Setup ("machine=$machine`n" + @'
own=$(ip -4 -o addr show eth0 | sed 's|.*inet \([0-9.]*\).*|\1|')
if [ $machine = home ]; then set -- --remote-key "$key" --remote-ip "$REMOTE"; else set -- --home-key "$key" --own-ip "$own"; fi
$setup $machine "$@" $topic > /dev/null < /dev/null
sed -i 's/^\([A-Z_]*\)=\(.*\)$/\1="\2"/' .env
echo '== check'
grep ROLE .env
./rv check 2>&1 < /dev/null || echo "ended with $?"
echo '== restorable'
./rv upgrade "$VERSION" > /dev/null 2>&1 < /dev/null || echo "ended with $?"
name=$(ls v/backup)
grep VERSION= "v/backup/$name/.env"
$setup restorable "$name" 2>&1 < /dev/null || echo "ended with $?"
'@)
    Assert-That "check finds nothing wrong with quotes in .env ($machine)" `
        ($told.check -match "RIVENDELL_ROLE=""$machine""" -and $told.check -match '(?m)^Everything here works\.$') $told.check
    Assert-That 'and an upgrade works, and its backup can be restored' `
        ($told.restorable -match 'VERSION="' -and $told.restorable -match '(?m)^quay\.io/bfren/rivendell' -and
        $told.restorable -notmatch 'ended with|(?m)^quay.*"') $told.restorable
}

Write-Host '== Test alerts' -ForegroundColor Cyan
$told = Invoke-Setup @'
$setup home --remote-key "$key" --remote-ip "$REMOTE" $topic > /dev/null < /dev/null
echo '== wrong'
echo 'ntfy answered 403' > /tmp/fake/test
./rv alerts test 2>&1 < /dev/null || echo refused
echo '== changed'
echo unset > /tmp/fake/test
./rv alerts test 2>&1 < /dev/null || echo refused
echo '== none'
: > /tmp/calls
./rv alerts --ntfy-url '' 2>&1 < /dev/null
cat /tmp/calls
./rv alerts test 2>&1 < /dev/null || echo refused
'@
Assert-That 'a test alert says why it was not sent' ($told.wrong -match "couldn't be sent: ntfy answered 403\s+refused") $told.wrong
Assert-That 'and if the settings have changed since the start' ($told.changed -match "hasn't started again") $told.changed
Assert-That 'and if there is no topic' ($told.none -match 'No alerts are set up on this machine') $told.none
Assert-That 'new settings are given to the containers at once' ($told.none -match '(?m)^compose up -d --wait$') $told.none

Write-Host '== What stops an upgrade' -ForegroundColor Cyan
$told = Invoke-Setup @'
# each must stop before anything is changed, so only 'done' is a bad end
try() { # name, answer for the remote's version (or -), arguments
    echo "== $1"
    rm -f /tmp/fake/http
    [ "$2" = - ] || printf "$2" > /tmp/fake/http
    shift 2
    : > /tmp/calls
    echo yes | ./rv upgrade "$@" 2>&1 || echo refused
    ! grep '^compose \(stop\|up\)' /tmp/calls || echo 'TOUCHED'
}
$setup home --remote-key "$key" --remote-ip "$REMOTE" $topic > /dev/null < /dev/null
try missing 'HTTP/1.1 200 OK\r\n\r\n99.9.9' 99.9.9
try older - 99.0.0
try old 'HTTP/1.1 404 Not Found\r\n\r\n' "$VERSION"
try forged 'HTTP/1.1 200 OK\r\n\r\n0.0.1\033[2J' 99.0.0
try silent '' 99.9.9
try told '' 99.9.9 --remote-upgraded
try back - 0.0.1 --remote-upgraded
try option - "$VERSION" --verbos
'@
foreach ($name in 'missing', 'older', 'old', 'forged', 'silent', 'told', 'back', 'option') {
    Assert-That "an upgrade that is refused changes and stops nothing ($name)" `
        ($told[$name] -match 'Nothing has been changed' -and $told[$name] -match '(?m)^refused$' -and $told[$name] -notmatch 'TOUCHED') $told[$name]
}
Assert-That 'a version that is not there is refused, and it shows why' `
    ($told.missing -match '(?m)^Downloading rivendell-setup 99\.9\.9\.\.\. failed\nmanifest unknown.*\nThere is no version 99\.9\.9') $told.missing
# a question from Compose would be hidden, and the upgrade would wait for an answer with Rivendell stopped (#145)
Assert-That 'an upgrade never waits for an answer to what it hides' ($told.missing -match 'answer: \[\]') $told.missing
Assert-That 'home is not upgraded before the remote' ($told.older -match "upgrade the remote first. It has $([regex]::Escape($version))\.") $told.older
Assert-That 'nor if the remote is too old to say its version' ($told.old -match 'upgrade the remote first. It has a version that is too old') $told.old
# as from a remote that has been taken over: the old check let through anything with a digit and two dots (#152)
Assert-That 'and an answer that is not a version is never printed' `
    ($told.forged -notmatch "`e" -and $told.forged -notmatch '0\.0\.1' -and $told.forged -match "The remote didn't say which version it has") $told.forged
# the tunnel can be down just after the remote is upgraded, so home must go on if it is told that it has been, and only
# then (#199). It stops at the version, which isn't there
Assert-That 'nor if the remote does not answer' `
    ($told.silent -match 'You need to upgrade the remote first' -and $told.silent -match 'add --remote-upgraded' -and
    $told.silent -notmatch 'There is no version') $told.silent
Assert-That 'unless it is told that the remote has been upgraded' `
    ($told.told -match 'There is no version 99\.9\.9' -and $told.told -notmatch 'upgrade the remote first') $told.told
# the app doesn't start with a newer version's database (#291)
Assert-That 'an older version is refused, and it says how to go back' `
    ($told.back -match '0\.0\.1 is older' -and $told.back -match './rv restore') $told.back
Assert-That 'an option that is not there is refused' ($told.option -match 'There is no option --verbos') $told.option

Write-Host '== Upgrading' -ForegroundColor Cyan
foreach ($machine in 'home', 'remote') {
    $told = Invoke-Setup ("machine=$machine`n" + @'
if [ $machine = home ]; then set -- --remote-key "$key" --remote-ip "$REMOTE"
else set -- --home-key "$key" --own-ip "$(ip -4 -o addr show eth0 | sed 's|.*inet \([0-9.]*\).*|\1|')"; fi
$setup $machine "$@" $topic > /dev/null < /dev/null
upgrade() {
    echo '# mine' >> docker-compose.yml
    : > /tmp/calls
    ./rv upgrade "$VERSION" "$@" 2>&1 < /dev/null || echo "ended with $?"
}
echo '== quiet'
upgrade
echo '== calls'
cat /tmp/calls
echo '== backup'
ls -A v/backup/*
echo '== verbose'
upgrade --verbose
echo '== refused'
sed -i 's|^NTFY_URL=.*|NTFY_URL=http://ntfy.invalid/x|' .env
ls v/backup | wc -l
upgrade
ls v/backup | wc -l
tail -n 1 docker-compose.yml
echo '== refusedcalls'
cat /tmp/calls
'@)
    # what Docker says about each container, and a line of the difference in docker-compose.yml
    $loud = 'Container rivendell|(?m)^-# mine'
    $missing = 'Stopping Rivendell', 'Backing up', 'Replacing the files', "Starting $version" |
        Where-Object { $told.quiet -notmatch "(?m)^$([regex]::Escape($_))\.\.\. done$" }
    Assert-That "an upgrade of $machine is quiet, with a line for each step" ($told.quiet -cnotmatch $loud -and -not $missing) $told.quiet
    Assert-That 'and does them in the right order' `
        ($told.calls -match '(?ms)^compose stop$.* backup$.* upgrade --from-rv$.*^compose up -d --wait$') $told.calls
    Assert-That 'and ends with a check' ($told.quiet -match '(?m)^Everything here works\.$') $told.quiet
    Assert-That 'and says what to do about changes to docker-compose.yml' ($told.quiet -match 'put them in docker-compose.override.yml') $told.quiet
    Assert-That 'and backs up first' ($told.quiet -match 'Backed up as \d' -and $told.backup -match '(?m)^v$' -and $told.backup -match '(?m)^\.env$') $told.backup
    Assert-That 'but shows everything if it is asked to' `
        ($told.verbose -cmatch 'Container rivendell' -and $told.verbose -cmatch '(?m)^-# mine') $told.verbose
    # before 0.6.0 plain http needed no leave, and a later version doesn't start without it, which on the remote cuts the
    # providers off from home (#153)
    $counts = [regex]::Matches($told.refused, '(?m)^\s*(\d+)$') | ForEach-Object { $_.Groups[1].Value }
    Assert-That "$machine is not upgraded with a topic over plain http that is not allowed, and says both ways out" `
        ($told.refused -match '(?m)^Backing up\.\.\. failed$' -and $told.refused -match 'NTFY_URL in .env is not an https address' -and
        $told.refused -match './rv alerts' -and $told.refused -match 'NTFY_ALLOW_HTTP=true') $told.refused
    Assert-That 'and the old version is started again, with nothing changed' `
        ($told.refused -match '(?m)^Starting Rivendell again\.\.\. done$' -and $told.refused -match 'nothing has been changed' -and
        $told.refused -match '(?m)^# mine$' -and $counts.Count -eq 2 -and $counts[0] -eq $counts[1] -and
        $told.refusedcalls -match '(?ms)^compose stop$.*^compose up -d --wait$' -and $told.refusedcalls -notmatch 'upgrade --from-rv') `
        ($told.refused + $told.refusedcalls)
}

$told = Invoke-Setup @'
$setup home --remote-key "$key" --remote-ip "$REMOTE" $topic > /dev/null < /dev/null
sed -i 's/:51820/:443/' v/wg/wg-rivendell.conf
echo '== port'
$setup upgrade 2>&1 < /dev/null
echo '# mine' >> v/wg/wg-rivendell.conf
echo '== other'
$setup upgrade 2>&1 < /dev/null
grep Endpoint v/wg/wg-rivendell.conf
'@
Assert-That "an upgrade keeps the tunnel's port" ($told.port -notmatch 'Replaced' -and $told.other -match "$([regex]::Escape($remote)):443") $told.port
Assert-That "and says what to do about other changes to the tunnel's settings" `
    ($told.other -match 'If you had made other changes to it, make them again') $told.other

Write-Host '== Backups' -ForegroundColor Cyan
$told = Invoke-Setup @'
$setup home --remote-key "$key" --remote-ip "$REMOTE" $topic > /dev/null < /dev/null
sqlite3 v/data/rivendell.db "CREATE TABLE zone (name TEXT, serial INTEGER); INSERT INTO zone VALUES ('example.com', 1);"
echo '== old'
# 8 with the new one. The newest 7 are kept however old they are, so only the oldest goes
mkdir -p v/backup/2020-01-01-2300 v/backup/mine v/backup/.2020-01-01-2300
for n in 1 2 3 4 5 6; do mkdir v/backup/2021-01-0$n-2300; done
./rv backup 2>&1 < /dev/null
ls -A v/backup
echo '== refused'
name=$(ls v/backup | grep '^20' | tail -n 1)
: > /tmp/calls
for bad in 2020-01-01-2300 mine .. "../backup/$name" "$name/" 2021-01-01-2300; do
    ./rv restore "$bad" 2>&1 < /dev/null || echo refused
done
sed -i 's/^RIVENDELL_ROLE=.*/RIVENDELL_ROLE=remote/' "v/backup/$name/.env"
./rv restore "$name" 2>&1 < /dev/null || echo refused
sed -i 's/^RIVENDELL_ROLE=.*/RIVENDELL_ROLE=home/' "v/backup/$name/.env"
echo '== damaged'
cp -p "v/backup/$name/v/data/rivendell.db" /tmp/good.db
dd if=/dev/urandom of="v/backup/$name/v/data/rivendell.db" bs=1 seek=100 count=2000 conv=notrunc 2> /dev/null
./rv restore "$name" 2>&1 < /dev/null || echo refused
echo '== calls'
cat /tmp/calls
echo '== whole'
cp -p /tmp/good.db "v/backup/$name/v/data/rivendell.db"
$setup restorable "$name" 2>&1 < /dev/null
echo '== unit'
# 9 with the new one, so 2 aren't among the newest 7
yesterday=$(date -d "@$(($(date +%s) - 86400))" +%Y-%m-%d)
for n in 1 2 3 4 5 6 7 8; do mkdir "v/backup/$yesterday-000$n"; done
sed -i 's/^BACKUP_KEEP_FOR=.*/BACKUP_KEEP_FOR=28/' .env
./rv backup 2>&1 < /dev/null
ls v/backup
$setup check 2>&1 < /dev/null
echo '== spaced'
for line in 'BACKUP_KEEP_FOR = 5' ' BACKUP_KEEP_FOR=6' 'export BACKUP_KEEP_FOR=7' 'BACKUP_KEEP_FOR= # 8'; do
    sed -i "s/^.*BACKUP_KEEP_FOR *=.*/$line/" .env
    $setup check 2>&1 < /dev/null
done
'@
Assert-That 'a new backup deletes only old ones, and what is left of one that was cut off' `
    ($told.old -match 'Backed up as \d' -and $told.old -notmatch '2020-01-01' -and $told.old -match '(?m)^2021-01-01-2300$' -and
    $told.old -match '(?m)^mine$') $told.old
Assert-That 'a name that is not a backup is refused, and so is one that is not whole or is of the other machine' `
    ([regex]::Matches($told.refused, 'There is no backup called').Count -eq 5 -and $told.refused -match "2021-01-01-2300 has no .env" -and
    $told.refused -match 'is a backup of the other machine: remote' -and
    [regex]::Matches($told.refused, '(?m)^refused$').Count -eq 7) $told.refused
Assert-That 'a damaged database is refused' `
    ($told.damaged -match 'The database in \S+ is damaged. Choose another backup. Nothing has been changed' -and $told.damaged -match '(?m)^refused$') $told.damaged
Assert-That 'and all of those before anything is stopped' ($told.calls -notmatch 'compose (stop|up)') $told.calls
Assert-That 'but not a whole one, and its images are listed' ($told.whole -match "(?m)^quay.io/bfren/rivendell:$([regex]::Escape($version))$") $told.whole
# Nushell reads a number by itself as nanoseconds, which would delete all but the newest 7 (#288)
Assert-That 'a time to keep backups for that has no unit deletes none that are newer than 28 days, and check says so' `
    ($told.unit -match 'Backed up as \d' -and [regex]::Matches($told.unit, '(?m)^\d{4}-\d\d-\d\d-000[1-8]$').Count -eq 8 -and
    $told.unit -match "BACKUP_KEEP_FOR in .env is 28, which isn't a time such as 28day") $told.unit
# Compose gives the app these, so the Backups page would show a time that the backups didn't go by (#287). It takes the
# last for a value, and not for a comment
Assert-That 'and it is read however Compose lets it be written' `
    ([regex]::Matches($told.spaced, "BACKUP_KEEP_FOR in .env is ([567]|# 8), which isn't a time").Count -eq 4) $told.spaced

$told = Invoke-Setup @'
$setup home --remote-key "$key" --remote-ip "$REMOTE" $topic > /dev/null < /dev/null
# script gives rv a terminal, which it needs to ask
answer() { { sleep 2; printf '%s\r' "$2"; sleep 1; } | script -q -c "./rv delete $1" /dev/null 2>&1 || true; }
echo '== last'
mkdir -p v/backup/2026-01-01-2300
answer 2026-01-01-2300 y
ls -A v/backup
echo '== reasons'
./rv backup > /dev/null 2>&1 < /dev/null
first=$(ls v/backup)
$setup backup --scheduled > /dev/null 2>&1 < /dev/null
$setup backup > /dev/null 2>&1 < /dev/null
$setup backup --stopped > /dev/null 2>&1 < /dev/null
for name in $(ls v/backup); do cat "v/backup/.$name.reason"; echo; done
stat -c 'mode %a' "v/backup/.$first.reason"
echo '== wrong'
mkdir v/backup/mine
for bad in 2020-01-01-2300 mine .. "../backup/$first" "$first/" ".$first" ""; do
    ./rv delete "$bad" 2>&1 < /dev/null || echo refused
done
./rv delete "$first" 2>&1 < /dev/null || echo refused
ls v/backup
echo '== no'
answer "$first" ''
answer "$first" n
ls v/backup
echo '== yes'
answer "$first" y
ls -A v/backup
'@
Assert-That 'each backup has the reason that it was made, which the app can read' `
    ($told.reasons -match '(?s)^manual\s+schedule\s+upgrade\s+restore\s+mode 644\s*$') $told.reasons
Assert-That 'only a backup can be deleted, and only where it can ask' `
    ([regex]::Matches($told.wrong, 'There is no backup called').Count -eq 6 -and $told.wrong -match 'Say which backup' -and
    $told.wrong -match 'run it in a terminal' -and [regex]::Matches($told.wrong, '(?m)^refused$').Count -eq 8 -and
    [regex]::Matches($told.wrong, '(?m)^20\S+$').Count -eq 4 -and $told.wrong -match '(?m)^mine$') $told.wrong
Assert-That 'and nothing is deleted without a yes' `
    ($told.no -match 'Delete the backup \S+ \(manual\)\?' -and [regex]::Matches($told.no, 'Nothing has been deleted').Count -eq 2 -and
    [regex]::Matches($told.no, '(?m)^20\S+$').Count -eq 4) $told.no
Assert-That 'and then only that backup and its reason are' `
    ($told.yes -match 'Deleted 20' -and [regex]::Matches($told.yes, '(?m)^20\S+$').Count -eq 3 -and
    [regex]::Matches($told.yes, '(?m)^\.20\S+\.reason$').Count -eq 3 -and $told.yes -match '(?m)^mine$') $told.yes
Assert-That 'and it says if it is the only one, and needs no reason' `
    ($told.last -match 'the only backup here' -and $told.last -match 'Delete the backup [\d-]+\?' -and
    $told.last -match 'Deleted 2026' -and $told.last -notmatch '(?m)^\.?20\S+$') $told.last

if ($failures.Count -gt 0) { throw "Setup check failed:`n - $($failures -join "`n - ")" }
Write-Host 'Setup check passed.' -ForegroundColor Green

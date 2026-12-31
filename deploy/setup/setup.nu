# Makes and checks the files that Rivendell needs on each machine. Its folder there is mounted at /rivendell.
#
# It never replaces a key or a value that is already there, so every command can be run again.

const root = "/rivendell"
const tunnel = "/rivendell/v/wg/wg-rivendell.conf"
const keys = "/rivendell/v/keys"
const named = "/rivendell/named.conf"
const env_file = "/rivendell/.env"
const zones_conf = "/rivendell/v/bind/zones.conf"
const compose = "/rivendell/docker-compose.yml"
const database = "/rivendell/v/data/rivendell.db"
const backups = "/rivendell/v/backup"
# The app shows only names that look like this (Backups.cs), and nothing else is ever deleted
const backup_name = '^\d{4}-\d{2}-\d{2}-\d{4}(-\d+)?$'
const ntfy_keys = [NTFY_URL NTFY_TOKEN]
# What an upgrade replaces in each folder, from the folder of the same machine in deploy/
const files = {
    home: {from: "primary", names: [docker-compose.yml named.conf rivendell.nft]}
    remote: {from: "relay", names: [docker-compose.yml]}
}

const octet = '(25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)'
const wg_key = '^[A-Za-z0-9+/]{42}[AEIMQUYcgkosw048]=$'

# Show what the commands do
def main [] {
    print "Makes and checks the files that Rivendell needs."
    print ""
    print "  home                        make the files at home"
    print "  remote                      make the files on the remote machine"
    print "  provider hurricane          on the remote: let Hurricane Electric in"
    print "  provider ADDRESS,ADDRESS    on the remote: let any other provider in. Hetzner is let in at first"
    print "  alerts                      change where alerts are sent, or send none"
    print "  alerts test                 send a test alert from this machine"
    print "  check                       look for anything that is wrong, and say what to do about it"
    print "  check DOMAIN                on the remote: the same, and whether home answers for that domain"
    print "  backup                      back up everything. At home this is also done every day at 23:00"
    print "  delete NAME                 delete one backup, after asking if you are sure"
    print "  restore NAME                stop, put back everything from that backup, and start again"
    print "  upgrade VERSION             back up, change to that version, start it and check it"
    print "  upgrade VERSION --verbose   the same, and show what Docker says and what is different in the files"
    print ""
    print "Run each as ./rv COMMAND, in Rivendell's folder. The steps are here:"
    print "https://github.com/bfren/rivendell/blob/main/deploy/README.md"
}

# The addresses to let in: those that each provider transfers from or takes NOTIFY at. DeployTests checks that they are
# the ones that Rivendell uses (#69)
const providers = {
    hetzner: ["213.239.242.238" "213.133.100.103" "193.47.99.3"]
    hurricane: ["216.218.133.2" "216.218.130.2"]
}

# Make the files at home
def "main home" [
    --remote-key: string    # The remote's public key
    --remote-ip: string     # The remote's public IPv4 address
    --ntfy-url: string      # The ntfy topic for alerts
    --ntfy-token: string    # The token for that topic
] {
    need_root
    if (find_role) == "remote" { stop "This folder has the remote's files in it. Run 'remote' here, not 'home'." }

    for file in $files.home.names { add_file $"primary/($file)" $file "644" }
    add_settings home
    make_secret
    add_file rv rv "755"
    folders [v v/keys v/named] "0:0" "755"
    folders [v/data v/bind] "1000:1000" "755"
    make_key
    for file in (glob $"($keys)/*.key") { protect $file }
    let public = tunnel_key "home.conf.example" "<home-private>"

    print $"\nHome's public key, for the remote:  ($public)\n"
    fill "<remote-public>" $remote_key "The remote's public key, which 'remote' prints" $wg_key --not $public
    fill "<remote-ipv4>" $remote_ip "The remote's public IPv4 address" (ip_pattern)
    # Rivendell needs it too: the names of keys for Hetzner have it in them. The remote may have moved since last time
    let address = remote_address
    write_env REMOTE_IP $address
    set_ntfy $ntfy_url $ntfy_token
    print "\nHome's files are ready."
}

# Make the files on the remote machine
def "main remote" [
    --home-key: string      # Home's public key
    --own-ip: string        # This machine's own IPv4 address
    --ntfy-url: string      # The ntfy topic for alerts
    --ntfy-token: string    # The token for that topic
] {
    need_root
    if (find_role) == "home" { stop "This folder has home's files in it. Run 'home' here, not 'remote'." }

    add_file "relay/docker-compose.yml" "docker-compose.yml" "644"
    add_settings remote
    add_file rv rv "755"
    folders [v] "0:0" "755"
    let public = tunnel_key "relay.conf.example" "<remote-private>"

    print $"\nThe remote's public key, for home:  ($public)\n"
    fill "<home-public>" $home_key "Home's public key, which 'home' prints" $wg_key --not $public
    let own = if $own_ip != null { $own_ip } else { own_address }
    set_env RELAY_IP $own "This machine's own IPv4 address, as 'ip addr' shows it" (ip_pattern)
    set_ntfy $ntfy_url $ntfy_token

    print "\nThe remote's files are ready. These must reach this machine from the internet:"
    print "  UDP 51820, and TCP and UDP 53"
    print $"Its own address is (read_env (settings) RELAY_IP). If its public one is different, it is behind"
    print "NAT, so forward those ports to it as well as allowing them in the cloud provider's firewall."
}

# Let a provider in, on the remote
def "main provider" [
    provider?: string   # hetzner, hurricane, or the addresses of another
] {
    need_root
    if (role) == "home" {
        stop "This command is only for the remote. If a provider needs it, the zone's settings in Rivendell show exactly what to run there."
    }
    let question = "hetzner, hurricane, or the addresses that it transfers from and takes NOTIFY at"
    let provider = value $provider $question $"^\(hetzner|hurricane|(ip_text)\(\\s*,\\s*(ip_text)\)*)$"
    let ips = if $provider in $providers { $providers | get $provider } else { $provider | split row "," | str trim }
    write_env SECONDARIES (secondaries | append $ips | uniq | str join ",")
    print $"The relay lets these in: (secondaries | str join ', ')"
    # nothing here can see what that firewall drops (#254)
    print "If your cloud provider's firewall limits who can reach port 53, allow these there too, over TCP and UDP."
}

# Change where this machine sends alerts
def "main alerts" [
    --ntfy-url: string      # The ntfy topic for alerts
    --ntfy-token: string    # The token for that topic
] {
    need_root
    role | ignore
    set_ntfy $ntfy_url $ntfy_token --replace
}

# The remote's public address, from the tunnel's settings, or asked for if they have a name instead
def remote_address []: nothing -> string {
    let host = endpoint
    if $host == null or $host == "<remote-ipv4>" { stop "v/wg/wg-rivendell.conf has no Endpoint yet. Run 'home' again." }
    let found = find_address $host
    if $found != null { return $found }
    let kept = kept_address
    if $kept != null { return $kept }
    value null $"The public IPv4 address of ($host)" (ip_pattern)
}

def endpoint []: nothing -> any {
    if not ($tunnel | path exists) { return null }
    open --raw $tunnel | parse --regex '(?m)^\s*Endpoint\s*=\s*(?<it>\S+):\d+' | get --optional 0.it
}

# WireGuard takes a name as well, but a provider needs the address
def find_address [host: string]: nothing -> any {
    if $host =~ (ip_pattern) { return $host }
    let answer = do { ^dig +short +time=2 +tries=1 A $host } | complete
    $answer.stdout | lines | where $it =~ (ip_pattern) | get --optional 0
}

# Until 0.2.0 it was in docker-compose.yml
def kept_address []: nothing -> any {
    let kept = compose_env REMOTE_IP
    if $kept != "" { return $kept }
    if not ($compose | path exists) { return null }
    open --raw $compose | parse --regex 'Rivendell__PrimaryAddress=(?<it>[0-9.]+)' | get --optional 0.it
}

# Look for mistakes in the files. It fails only if it can't look, and rv counts the lines by how they start
def "main check" [] {
    need_root
    let role = role
    let problems = (if $role == "home" { check_home } else { check_remote }) ++ (check_alerts)
    for problem in $problems { print $"PROBLEM: ($problem)" }
    if ($problems | is-empty) { print "ok:      the files are right" }
    for warning in ((check_strays) ++ (check_versions $role) ++ (if $role == "home" { check_backups } else { [] })) { print $"warning: ($warning)" }
    # a choice, so it isn't a warning (#146)
    if ($ntfy_keys | all {|x| (read_env (settings) $x) == "" }) {
        print "note:    no alerts are set up. To add them: ./rv alerts"
    }
    if (compose_env NTFY_ALLOW_HTTP) == "true" {
        print "note:    NTFY_ALLOW_HTTP is on, so an http topic sends its token unencrypted with every alert"
    }
}

# List the images that a machine needs for this version, one on each line, for rv to get before it upgrades
def "main images" [
    role: string    # home or remote
] {
    let from = $files | get $role | get from
    print_images $"/setup/($from)/docker-compose.yml" $"/setup/($from)/.env.example"
}

def print_images [compose: string, env_file: string] {
    let settings = open --raw $env_file | into string
    open --raw $compose
    | parse --regex '(?m)^\s*image: (?<name>[^$\s]+)\$\{(?<key>\w+)'
    | each {|x| print $"($x.name)(compose_env $x.key $settings)" }
    | ignore
}

# Back up everything that a complete restore needs. Every rv runs it without a flag before it upgrades, also those from
# before this version
def "main backup" [
    --alone      # Not before an upgrade, so a topic that would stop the new version doesn't matter
    --scheduled  # The daily one, which isn't before an upgrade either
    --stopped    # Before a restore: Rivendell isn't running, and no old backup is deleted, or it could be the one to restore
] {
    need_root
    role | ignore
    # rv then starts the old version again. This one wouldn't start, and without the relay the providers can't reach
    # home. An rv from before this version runs it too, so the check has to be here and not in rv (#153)
    if not ($alone or $scheduled or $stopped) {
        for problem in (check_topic) {
            stop $"($problem)\nNothing has been backed up or changed. Put it right, then upgrade again."
        }
    }
    # the Backups page says what each of these means (Backups.cs)
    let reason = if $stopped { "restore" } else if $scheduled { "schedule" } else if $alone { "manual" } else { "upgrade" }
    let name = make_backup $stopped $reason
    if not $stopped { delete_old_backups }
    print $"Backed up as ($name). It has your keys in it, so keep it private.\nTo go back to it: ./rv restore ($name)"
}

# Delete one backup, whole or not. There is no way to skip the question, because this can't be undone (#296)
def "main delete" [
    name: string    # The backup's name
] {
    need_root
    let names = backup_names
    # this also means that the name can't be a path to anything else
    if $name not-in $names { stop $"There is no backup called ($name). Nothing has been deleted." }
    if not (is-terminal --stdin) {
        stop "This asks if you are sure, so run it in a terminal. Nothing has been deleted."
    }
    let file = reason_file $name
    let reason = if ($file | path exists) { $" \((open --raw $file | into string | str trim))" } else { "" }
    if ($names | length) == 1 { print "This is the only backup here." }
    let answer = input $"Delete the backup ($name)($reason)? This can't be undone. [y/N] " | str trim
    if $answer !~ '(?i)^y(es)?$' { stop "Nothing has been deleted." }
    delete_backups [$name]
    print $"Deleted ($name)."
}

# Check that a backup can be restored, and list the images that it needs, for rv to get before it stops anything
def "main restorable" [
    name: string    # The backup's name
] {
    need_root
    find_backup $name | ignore
    # a restore moves what is in v and then deletes it, which would empty a disk of someone's own
    let disks = open --raw /proc/self/mountinfo | into string | lines | each { split row " " | get 4 }
        | where $it =~ '^/rivendell/v/' and $it !~ '^/rivendell/v/backup(/|$)' | str replace "/rivendell/" ""
    if ($disks | is-not-empty) {
        stop $"Another disk or folder is mounted at ($disks | str join ', '), and a restore would delete what is on it. Unmount it first. Nothing has been changed."
    }
    let from = $backups | path join $name
    print_images $"($from)/docker-compose.yml" $"($from)/.env"
}

# Put back everything from a backup. rv has stopped Rivendell and backed up what is there now
def "main restore" [
    name: string    # The backup's name
] {
    need_root
    let role = role
    let from = find_backup $name

    # what the providers may have now, which the serials must be higher than
    for file in (glob $"($database)*") { ^cp $file /tmp/ }

    # everything that can fail for want of space or a good backup is done beside what is there, before any of that goes.
    # The paths that are deleted are written out in full, so that a mistake can't delete anything else
    ^rm -rf /rivendell/v/.restore /rivendell/v/.replaced
    try {
        ^cp -a $"($from)/v" /rivendell/v/.restore
        if $role == "home" { raise_serials /rivendell/v/.restore/data/rivendell.db }
    } catch {|e|
        ^rm -rf /rivendell/v/.restore
        stop $"The backup couldn't be copied, so no files have been changed: ($e.msg)"
    }

    # moved, which needs no space. What is there goes first, because a folder can't replace one that has files in it
    let new = ls --all --short-names /rivendell/v/.restore | get name
    mkdir /rivendell/v/.replaced
    for item in ([bind data keys named wg] ++ $new | uniq) {
        if ($"/rivendell/v/($item)" | path exists) { ^mv $"/rivendell/v/($item)" /rivendell/v/.replaced/ }
    }
    for item in $new { ^mv $"/rivendell/v/.restore/($item)" /rivendell/v/ }
    ^rm -rf /rivendell/v/.restore /rivendell/v/.replaced
    # it may not have been there then, and Docker would go on reading it
    ^rm -f /rivendell/docker-compose.override.yml
    # each by itself, because copying the folder would give this one its mode, and only root can open a backup
    for item in (ls --all --short-names $from | get name | where $it != "v") { ^cp -a $"($from)/($item)" $"($root)/" }

    print $"Restored ($name)."
}

# The folder of a backup, once it is known to be whole
def find_backup [name: string]: nothing -> string {
    let path = $backups | path join $name
    # the name first, because it becomes part of a path
    if $name !~ $backup_name or not ($path | path exists) {
        stop $"There is no backup called ($name). Nothing has been changed.\nThe newest are: (backup_names | last 5 | str join ', ')"
    }
    for file in [.env docker-compose.yml rv] {
        if not ($path | path join $file | path exists) { stop $"($name) has no ($file), so it isn't a whole backup. Nothing has been changed." }
    }
    let theirs = compose_env RIVENDELL_ROLE (open --raw $"($path)/.env" | into string)
    if $theirs not-in ["" (role)] { stop $"($name) is a backup of the other machine: ($theirs). Nothing has been changed." }
    let copy = $path | path join "v/data/rivendell.db"
    if ($copy | path exists) and not (is_whole $copy) {
        stop $"The database in ($name) is damaged. Choose another backup. Nothing has been changed."
    }
    $path
}

def backup_names []: nothing -> list<string> {
    if not ($backups | path exists) { return [] }
    ls --short-names $backups | where type == dir and name =~ $backup_name | get name | sort
}

# Why a backup was made. It is beside the backup, because the app can't open one, and isn't in its name, because versions
# before this one couldn't restore it (#295)
def reason_file [name: string]: nothing -> string { $"($backups)/.($name).reason" }

# Whether SQLite can read a copy of the database. It is read from another place, because opening it can write beside it
def is_whole [path: string]: nothing -> bool {
    # deleted afterwards, because the daily container runs for months, and the keys are in it
    ^rm -rf /tmp/check
    mkdir /tmp/check
    for file in (glob $"($path)*") { ^cp $file /tmp/check/ }
    let checked = do { ^sqlite3 /tmp/check/rivendell.db "PRAGMA quick_check" } | complete
    ^rm -rf /tmp/check
    $checked.exit_code == 0 and ($checked.stdout | str trim) == "ok"
}

# Copy everything to a new folder, and return its name. It has another name until it is finished, so that half a backup
# is never listed or restored
def make_backup [stopped: bool, reason: string]: nothing -> string {
    mkdir $backups
    let now = date now | format date "%Y-%m-%d-%H%M"
    # there can be two in a minute, and in the hour that a clock goes back
    let name = [$now] ++ (2..99 | each {|x| $"($now)-($x)" }) | where {|x| not ($backups | path join $x | path exists) } | first
    let part = $backups | path join $".($name)"
    # outside the try, because if it is there already, another backup is making it
    ^mkdir -m 700 $part
    try {
        ^install -d -m 755 -o 0 -g 0 $"($part)/v"
        for file in ([.env rv docker-compose.override.yml] ++ ($files | get (role) | get names)) {
            if ($root | path join $file | path exists) { ^cp -a $"($root)/($file)" $"($part)/" }
        }
        # not the other backups. The database can't be copied as a file while the app has it open
        let skip = [backup .restore .replaced] ++ (if $stopped { [] } else { [data] })
        for item in (ls --all --short-names $"($root)/v" | get name | where $it not-in $skip) {
            copy_item $"($root)/v/($item)" $"($part)/v/($item)"
        }
        if not $stopped and ($"($root)/v/data" | path exists) { copy_data $"($part)/v/data" }
        $reason | save --force --raw (reason_file $name)
        ^mv $part $"($backups)/($name)"
    } catch {|e|
        # $part always ends with a dot and a date
        ^rm -rf $part (reason_file $name)
        stop $"The backup failed: ($e.msg)"
    }
    $name
}

# Copy a file or a folder. The app and BIND may be replacing files in it, and cp fails if one goes before it is copied
def copy_item [from: string, to: string] {
    for left in [2 1 0] {
        let copied = do { ^cp -a $from $to } | complete
        if $copied.exit_code == 0 { return }
        if $left == 0 { error make {msg: ($copied.stderr | str trim)} }
        ^rm -rf $to
        sleep 1sec
    }
}

# Copy the database while the app may be writing to it
def copy_data [to: string] {
    ^install -d -m 755 -o 1000 -g 1000 $to
    if not ($database | path exists) { return }
    let copy = $"($to)/rivendell.db"
    # made first, so that nobody else can read it at any time
    ^install -m 600 -o 1000 -g 1000 /dev/null $copy
    ^sqlite3 $database ".timeout 10000" $".backup '($copy)'"
    if not (is_whole $copy) { error make {msg: "the copy of the database is damaged"} }
}

# Delete backups that are too old, and what is left of any that were cut off. Call this only once there is a new one
def delete_old_backups [] {
    let oldest = (date now) - (keep_for | default 28day) | format date "%Y-%m-%d-%H%M"
    let cut_off = (date now) - 1day | format date ".%Y-%m-%d-%H%M"
    let parts = ls --all --short-names $backups | where type == dir and name starts-with "." | get name
        | where {|x| ($x | str substring 1..) =~ $backup_name and $x < $cut_off }
    # never the newest 7, so that a clock that is months ahead can't delete them all
    delete_backups (backup_names | drop 7 | where $it < $oldest)
    for part in $parts { ^rm -rf $"($backups)/($part)" $"($backups)/($part).reason" }
}

# Delete backups, whose names must be from backup_names, so that none can be the folder itself or be outside it. Each is
# renamed first, so that if this is cut off, half a backup is never listed, and a later backup deletes the rest
def delete_backups [names: list<string>] {
    for name in $names {
        ^mv $"($backups)/($name)" $"($backups)/.($name)"
        ^rm -rf $"($backups)/.($name)" (reason_file $name)
    }
}

# Give every restored zone a higher serial than the providers can have, or they would ignore its records. This is here
# and not in the app, because the app that is restored may be from before backups. The app starts a day at 00, so 99 is
# past any that it gave today unless a zone changed 100 times. A restore goes past that too, so the database that was
# here counts as well, if it can be read
def raise_serials [database: string] {
    if not ($database | path exists) { return }
    let today = "CAST(strftime('%Y%m%d', 'now') AS INTEGER) * 100 + 99"
    let was = "ATTACH '/tmp/rivendell.db' AS was;
        UPDATE zone SET serial = max(serial, coalesce((SELECT serial FROM was.zone x WHERE x.name = zone.name), 0))"
    if ("/tmp/rivendell.db" | path exists) {
        let done = do { ^sqlite3 -bail $database $was } | complete
        if $done.exit_code != 0 { print "The database that was here couldn't be read, so the serials go by today's date." }
    }
    ^sqlite3 -bail $database $"UPDATE zone SET serial = max\(serial, ($today)\) + 1"
}

# How long backups are kept: BACKUP_KEEP_FOR in .env, written as Nushell writes a time, or nothing if it isn't one. The
# app's start script (overlay) has the same rules, for the Backups page
def keep_for []: nothing -> any {
    let text = compose_env BACKUP_KEEP_FOR
    if $text !~ '[a-z]' { return null } # Nushell would read a number with no unit as nanoseconds (#288)
    try {
        let given = $text | into duration
        if $given >= 0sec { $given } else { null }
    } catch { null }
}

# Replace the files with this version's, and keep the keys and settings
def "main upgrade" [
    --from-rv    # rv does the rest, so don't say how
] {
    need_root
    let role = role
    # Run by hand, this comes before rv's backup, which would then refuse too late: rv would start the new version, and
    # that doesn't start (#153)
    for problem in (check_topic) { stop $"($problem)\nNothing has been changed. Put it right, then run this again." }
    # .env first, because the address may be only in the old docker-compose.yml
    let address = if $role == "home" { remote_address } else { "" }
    add_settings $role
    let example = open --raw $"/setup/($files | get $role | get from)/.env.example"
    for key in [RIVENDELL_ROLE RIVENDELL_VERSION BF_BIND_VERSION] {
        if $key in (env_keys $example) { write_env $key (read_env $example $key) }
    }
    if $role == "home" { write_env REMOTE_IP $address }
    # 0.6.0 and earlier had none, and the app believed a user name from anything that could reach it (#150)
    if $role == "home" and (make_secret) {
        # not the secret itself, which would stay in the terminal's history: the steps read it from .env (#187)
        print "Rivendell now lets nobody in until your proxy has its new secret. Do this now:"
        print "https://github.com/bfren/rivendell/blob/main/deploy/README.md#the-proxys-secret"
    }

    let mine = $files | get $role
    for file in $mine.names { replace $file (open --raw $"/setup/($mine.from)/($file)") --diff }
    replace rv (open --raw /setup/rv)
    if $role == "home" { upgrade_tunnel }

    # alerts are optional, and 'check' says if there are none. rv starts it at once, and 'check' says what else is empty,
    # so then only what Compose can't start without matters here (#145)
    let needed = if $from_rv {
        open --raw $compose | parse --regex '\$\{(?<key>\w+):\?' | get key
    } else {
        env_keys $example | where $it not-in $ntfy_keys
    }
    for key in ($needed | uniq | where {|x| (read_env (settings) $x) == "" }) {
        print $"Fill in ($key) in .env before you start it. The lines above it say what it is."
    }
    if not $from_rv { print $"\nThe files are ready. To back up and start: ./rv upgrade (read_env $example RIVENDELL_VERSION)" }
}

# Home's end of the tunnel can change with a version, and its keys are in the same file
def upgrade_tunnel [] {
    let text = open --raw $tunnel
    let values = {
        "<home-private>": '(?m)^\s*PrivateKey\s*=\s*(?<it>\S+)'
        "<remote-public>": '(?m)^\s*PublicKey\s*=\s*(?<it>\S+)'
        "<remote-ipv4>:51820": '(?m)^\s*Endpoint\s*=\s*(?<it>\S+:\d+)' # with the port, which may be another (#291)
    }
    let example = open --raw /setup/wireguard/home.conf.example
    let new = $values | transpose gap pattern | reduce --fold $example {|x, conf|
        let it = $text | parse --regex $x.pattern | get --optional 0.it
        if $it == null { stop $"v/wg/wg-rivendell.conf has no value for ($x.gap). Run 'home' again." }
        $conf | str replace $x.gap $it
    }
    replace "v/wg/wg-rivendell.conf" $new
}

# Replace a file if it differs, and keep the old one beside it. rv asks for what changed to be shown with a variable and
# not a flag, because it also runs older images, which would refuse one. Never show it for a file that has keys in it
def replace [file: string, text: string, --diff] {
    let path = $root | path join $file
    if not ($path | path exists) {
        let owner = ^stat -c "%u:%g" $root | split row ":"
        ^install -m (if $file == "rv" { "755" } else { "644" }) -o $owner.0 -g $owner.1 /dev/null $path
        $text | save --force --raw $path
        print $"Made ($file)."
        return
    }
    if (open --raw $path | into string) == $text { return }
    ^cp -p $path $"($path).old"
    $text | save --force --raw $path
    print $"Replaced ($file). The one that was here is now ($file).old."
    if $diff and ($env.RIVENDELL_VERBOSE? | default "") != "" {
        print (do { ^diff -u -L $"($file).old" -L $file $"($path).old" $path } | complete | get stdout)
    }
    if $file == "docker-compose.yml" { print "If you had made changes to it, put them in docker-compose.override.yml." }
    if $path == $tunnel { print "If you had made other changes to it, make them again. It has the same keys, address and port." }
}


#======================================================================================================================
# Checks
#======================================================================================================================

def check_home []: nothing -> list<string> {
    mut found = check_tunnel
    for file in $files.home.names {
        if not ($root | path join $file | path exists) { $found ++= [$"($file) is missing. Run 'home' again."] }
    }
    for folder in [v/data v/bind] {
        if (mode $folder | str starts-with "1000:") { continue }
        $found ++= [$"($folder) must belong to user 1000, which the app runs as. Run 'home' again."]
    }

    # BIND can't open a key that it doesn't own or share a group with, and nobody else should read one
    for file in (glob $"($keys)/*.key") {
        let short = $file | path relative-to $root
        if (mode $short) != "0:1000 640" { $found ++= [$"($short) has the wrong owner or mode. Run 'home' again."] }
    }
    if not ($named | path exists) or not ($tunnel | path exists) { return $found }

    let host = endpoint
    let address = compose_env REMOTE_IP
    let now = if $host == null { null } else { find_address $host }
    if (read_env (settings) PROXY_SECRET) == "" { $found ++= ["PROXY_SECRET in .env is empty. Run 'home' again."] }
    if $host == null {
        $found ++= ["v/wg/wg-rivendell.conf has no Endpoint, which is the remote's address and port."]
    } else if $address == "" {
        $found ++= ["REMOTE_IP in .env is empty. Run 'home' again."]
    } else if $now != null and $address != $now {
        $found ++= [$"REMOTE_IP in .env is ($address), but the tunnel goes to ($now).
         Run 'home' again, then docker compose up -d --wait, and then docker compose restart wg, so that the tunnel
         takes the new address. Then make a new key for each zone at Hetzner, in the zone's settings: the name of the
         old one has the old address in it."]
    }

    # the app leaves out a provider that it has no key for, and says so in a comment
    if ($zones_conf | path exists) {
        for lost in (open --raw $zones_conf | parse --regex '(?m)^// (?<zone>\S+) has no secret for its key (?<name>\S+)$') {
            $found ++= [$"($lost.zone) has lost the secret of its key ($lost.name), so BIND lets nobody copy the zone with it.
         The zone's settings in Rivendell say what to do."]
        }
    }

    # before the app first starts there are no zones to include
    let conf = open --raw $named
    let test = mktemp --tmpdir
    let include = '(?m)^include .*zones\.conf.*$'
    let now = if ($zones_conf | path exists) { $conf } else { $conf | str replace --regex $include "" }
    $now | save --force --raw $test
    let checked = do { ^named-checkconf $test } | complete
    if $checked.exit_code != 0 {
        let why = $checked.stdout + $checked.stderr | str replace --all $test "named.conf" | str trim
        $found ++= [$"BIND would refuse its configuration:\n($why)"]
    }

    $found
}

def check_remote []: nothing -> list<string> {
    mut found = check_tunnel
    if not ($root | path join docker-compose.yml | path exists) {
        $found ++= ["docker-compose.yml is missing. Run 'remote' again."]
    }
    for key in [RELAY_IP SECONDARIES] {
        if (compose_env $key) == "" { $found ++= [$"($key) in .env is empty. Run 'remote' again."] }
    }
    for ip in (secondaries | where $it !~ (ip_pattern)) {
        $found ++= [$"'($ip)' in SECONDARIES in .env is not an IPv4 address."]
    }
    if ($tunnel | path exists) {
        let allowed = open --raw $tunnel | parse --regex '(?m)^\s*AllowedIPs\s*=\s*(?<ips>.*?)\s*$' | get --optional 0.ips
        if $allowed != "10.18.7.2/32" {
            $found ++= ["AllowedIPs in v/wg/wg-rivendell.conf must be 10.18.7.2/32 on the remote."]
        }
    }
    let own = compose_env RELAY_IP
    let here = ^ip -4 -o addr | parse --regex 'inet (?<ip>[0-9.]+)' | get ip
    if $own != "" and (own_address) != null and $own not-in $here {
        $found ++= [$"RELAY_IP in .env is ($own), but this machine's own address is (own_address). Use that one."]
    }
    print $"The relay lets these in: (secondaries | str join ', ')"
    $found
}

# Keys that Rivendell doesn't use. They do no harm to it, but someone could find them there
def check_strays []: nothing -> list<string> {
    let known = [v/keys v/named v/backup src backups] | each {|x| [-not -path $"($root)/($x)/*"] } | flatten
    ^find $root -name "*.key" ...$known
    | lines
    | each {|x| $"($x | path relative-to $root) is a key outside v/keys, which Rivendell doesn't use.
         If it is a copy, keep it somewhere private." }
}

# Both empty is a choice to have no alerts, but only one is a mistake
def check_alerts []: nothing -> list<string> {
    let empty = $ntfy_keys | where {|x| (read_env (settings) $x) == "" }
    if ($empty | length) != 1 { return (check_topic) }
    [$"($empty.0) in .env is empty, and Rivendell doesn't start with only one of NTFY_URL and NTFY_TOKEN.
         Run: ./rv alerts"]
}

# Over plain http the token goes unencrypted with every alert, so the app and the relay refuse that unless it is asked
# for, and anything else always (#153). The topic is left out, because it can have a password in it
def check_topic []: nothing -> list<string> {
    let url = compose_env NTFY_URL
    if $url == "" or $url =~ $"^(topic_scheme)://\\S" { return [] }
    ["NTFY_URL in .env is not an https address, and this version of Rivendell doesn't start with one.
         Either change it: ./rv alerts
         Or, for an ntfy on your own network, allow http: put NTFY_ALLOW_HTTP=true in .env, then run
         docker compose up -d --wait. The token then goes unencrypted with every alert."]
}

# The schemes that a topic may have, in any case, as the app and the relay read them
def topic_scheme []: nothing -> string {
    if (compose_env NTFY_ALLOW_HTTP) == "true" { "(?i:https?)" } else { "(?i:https)" }
}

# A version that was changed by hand has the wrong files, and one that was upgraded has the right ones
def check_versions [role: string]: nothing -> list<string> {
    let mine = $files | get $role
    let version = read_env (settings) RIVENDELL_VERSION
    $mine.names
    | where {|x| $root | path join $x | path exists }
    | where {|x| (open --raw ($root | path join $x) | into string) != (open --raw $"/setup/($mine.from)/($x)") }
    | each {|x| $"($x) isn't the one that this version comes with. To replace it: ./rv upgrade ($version)" }
}

# As long as the app waits before it sends an alert (Alerter.cs)
def check_backups []: nothing -> list<string> {
    mut found = []
    let keep = compose_env BACKUP_KEEP_FOR
    if $keep != "" and (keep_for) == null {
        $found ++= [$"BACKUP_KEEP_FOR in .env is ($keep), which isn't a time such as 28day, so backups are kept for 28 days."]
    }
    let newest = backup_names | reverse | get --optional 0
    let limit = (date now) - 36hr | format date "%Y-%m-%d-%H%M"
    if $newest != null and $newest < $limit {
        $found ++= [$"The newest backup is ($newest), but there should be one every day.
         Run ./rv backup, and if that works, to see why: docker compose logs --tail 30 backup"]
    }
    $found
}

def check_tunnel []: nothing -> list<string> {
    if not ($tunnel | path exists) { return ["v/wg/wg-rivendell.conf is missing. Run 'home' or 'remote' again."] }
    mut found = []
    if (mode v/wg) != "0:0 700" or (mode v/wg/wg-rivendell.conf) != "0:0 600" {
        $found ++= ["v/wg must belong to root, and nobody else may read it. Run 'home' or 'remote' again."]
    }
    let ends = open --raw $tunnel | parse --regex '(?m)^\s*(?<name>PrivateKey|PublicKey)\s*=\s*(?<key>\S+)'
    if ($ends | length) == 2 and ($ends | all {|x| $x.key =~ $wg_key }) {
        print $"This end's public key:   ($ends | where name == PrivateKey | get 0.key | ^wg pubkey | str trim)"
        print $"The other's public key:  ($ends | where name == PublicKey | get 0.key)"
    }
    # comments may use < and >
    for gap in (open --raw $tunnel | lines | where $it !~ '^\s*#' | where $it =~ '<[a-z0-9-]+>') {
        $found ++= [$"v/wg/wg-rivendell.conf is not finished: ($gap | str trim). Run 'home' or 'remote' again."]
    }
    $found
}


#======================================================================================================================
# Files and keys
#======================================================================================================================

def need_root [] {
    if not ($root | path exists) { stop 'Mount the folder for Rivendell: -v "$PWD:/rivendell"' }
}

# Which machine this is. Until 0.2.0 it wasn't in .env, and only home had named.conf (#88)
def find_role []: nothing -> any {
    let role = compose_env RIVENDELL_ROLE
    if $role in ["home" "remote"] { return $role }
    if $role != "" { stop $"RIVENDELL_ROLE in .env is '($role)', but must be home or remote." }
    if ($named | path exists) { return "home" }
    if (read_env (settings) RELAY_IP) != "" { return "remote" }
    null
}

def role []: nothing -> string {
    let found = find_role
    if $found != null { return $found }
    stop "Rivendell's files aren't in this folder, so nothing has been done.
If Rivendell is already on this machine, go to its folder. This says where it was started from:
  docker ps -a --format '{{.Names}}  {{.Label \"com.docker.compose.project.working_dir\"}}'
Only if it has never been on this machine, run 'home' or 'remote' here: they make new keys."
}

# Copy a file, for whoever owns the folder to edit, unless there is one already
def add_file [from: string, to: string, mode: string] {
    let path = $root | path join $to
    if ($path | path exists) { print $"Keeping ($to)."; return }
    let owner = ^stat -c "%u:%g" $root | split row ":"
    ^install -m $mode -o $owner.0 -g $owner.1 $"/setup/($from)" $path
    print $"Made ($to)."
}

def folders [names: list<string>, owner: string, mode: string] {
    for name in $names {
        let path = $root | path join $name
        if not ($path | path exists) { mkdir $path; ^chmod $mode $path }
        # BIND's image gives v/named to its own user
        if $name != "v/named" { ^chown $owner $path }
    }
}

# Make the key that controls BIND, unless there is one already, and let only root and BIND read it
def make_key [] {
    let path = $keys | path join rndc.key
    if ($path | path exists) {
        print "Keeping v/keys/rndc.key."
        protect $path
        return
    }
    let key = ^tsig-keygen -a hmac-sha256 rndc-key
    ^install -m 640 -o 0 -g 1000 /dev/null $path
    $"($key)\n" | save --force --raw $path
    print "Made v/keys/rndc.key."
}

# Make what the proxy sends to show that a request came through it, unless there is one already. Says if it made one
def make_secret []: nothing -> bool {
    if (read_env (settings) PROXY_SECRET) != "" { return false }
    write_env PROXY_SECRET (open --raw /dev/urandom | first 32 | encode hex)
    true
}

# Let only root and BIND read a key
def protect [path: string] {
    ^chown 0:1000 $path
    ^chmod 640 $path
}

# Make the tunnel's settings with a new private key, unless they are there already, and return the public key
def tunnel_key [example: string, gap: string]: nothing -> string {
    ^install -d -m 700 -o 0 -g 0 ($tunnel | path dirname)
    if ($tunnel | path exists) {
        print "Keeping v/wg/wg-rivendell.conf."
        ^chown 0:0 $tunnel
        ^chmod 600 $tunnel
    } else {
        ^install -m 600 -o 0 -g 0 $"/setup/wireguard/($example)" $tunnel
        print "Made v/wg/wg-rivendell.conf."
    }
    let text = open --raw $tunnel
    if ($text | str contains $gap) {
        $text | str replace $gap (^wg genkey | str trim) | save --force --raw $tunnel
    }
    let private = (
        open --raw $tunnel
        | parse --regex '(?m)^\s*PrivateKey\s*=\s*(?<key>\S+)'
        | get --optional 0.key
        | default ""
    )
    if $private !~ $wg_key { stop "PrivateKey in v/wg/wg-rivendell.conf is not a WireGuard key." }
    $private | ^wg pubkey | str trim
}

# Fill in a gap in the tunnel's settings, if it is still there
def fill [gap: string, given: any, question: string, pattern: string, --not: string] {
    let text = open --raw $tunnel
    if not ($text | str contains $gap) { return }
    let answer = value $given $question $pattern --not $not
    $text | str replace $gap $answer | save --force --raw $tunnel
}

def mode [path: string]: nothing -> string {
    let path = $root | path join $path
    if ($path | path exists) { ^stat -c "%u:%g %a" $path | str trim } else { "missing" }
}


#======================================================================================================================
# Addresses
#======================================================================================================================

def ip_text []: nothing -> string { $"($octet)\(\\.($octet)\){3}" }

def ip_pattern []: nothing -> string { $"^(ip_text)$" }

# This machine's own address, if this can see the host's network
def own_address []: nothing -> any {
    let route = do { ^ip -4 route get 1.1.1.1 } | complete
    if $route.exit_code != 0 { return null }
    $route.stdout | parse --regex 'src (?<ip>[0-9.]+)' | get --optional 0.ip
}


#======================================================================================================================
# .env
#======================================================================================================================

def settings []: nothing -> string {
    if ($env_file | path exists) { open --raw $env_file | into string } else { "" }
}

# Make .env, or add what isn't in it yet, each with the lines that say what it is, and after the setting that it follows
# in the example, so that those for one thing stay together (#187). What is there stays as it is
# Only the folder's owner can read it, because it has the ntfy token in it. Until 0.5.0 anyone could at home (#123)
def add_settings [role: string] {
    let from = $"($files | get $role | get from)/.env.example"
    if not ($env_file | path exists) { add_file $from ".env" "600"; return }
    ^chown (^stat -c "%u:%g" $root | str trim) $env_file
    ^chmod 600 $env_file
    let text = settings
    let mine = env_keys $text
    let example = open --raw $"/setup/($from)"
    let order = env_keys $example
    let new = $example
        | parse --regex '(?m)(?<it>(?:^#.*\n)*^(?<key>[A-Z_]+)=.*)$'
        | where key not-in $mine
    if ($new | is-empty) { return }
    $new
    | reduce --fold ($text | lines) {|setting, all|
        let earlier = $order | take while {|x| $x != $setting.key }
        let found = if ($earlier | is-empty) { [] } else {
            $all | enumerate | where {|x| $x.item | str starts-with $"($earlier | last)=" } | get index
        }
        let at = if ($found | is-empty) { $all | length } else { ($found | last) + 1 }
        let gap = if ($setting.it | str starts-with "#") { [""] } else { [] }
        ($all | first $at) ++ $gap ++ ($setting.it | lines) ++ ($all | skip $at)
    }
    | str join "\n" | $in + "\n" | save --force --raw $env_file
    print $"Added ($new | get key | str join ', ') to .env."
}

def secondaries []: nothing -> list<string> {
    # without its quotes, or 'provider' would add to it after them (#291). An address has no $ that needs them
    compose_env SECONDARIES | split row "," | str trim | where $it != ""
}

def env_keys [text: string]: nothing -> list<string> {
    $text | parse --regex '(?m)^(?<key>[A-Z_]+)=' | get key
}

def read_env [text: string, key: string]: nothing -> string {
    $text
    | lines
    | where ($it | str starts-with $"($key)=")
    | reverse # the last one counts, as for Docker Compose
    | get --optional 0
    | default ""
    | str substring (($key | str length) + 1)..
    | str trim
}

# A setting as Docker Compose gives it to a container, however its line is spaced, and without its quotes or a comment
# after it, or a topic that works when it is written by hand would be refused here. Only for looking: what is written
# back must be read with read_env, which keeps the quotes that stop Compose reading a $ as its own (#153)
def compose_env [
    key: string
    text?: string    # another .env, such as a backup's
]: nothing -> string {
    $text | default (settings)
    | lines
    | parse --regex ('^\s*(?:export\s+)?' + $key + '\s*=(?<it>.*)$')
    | get it
    | reverse # the last one counts
    | get --optional 0
    | default ""
    | str trim # first, because Compose takes a # that nothing comes before as the value
    | str replace --regex '\s+#.*$' ""
    | str trim
    | str replace --regex `^"(.*)"$|^'(.*)'$` "$1$2"
}

def write_env [key: string, value: string] {
    let text = settings
    if $key not-in (env_keys $text) { stop $"There is no ($key) in .env." }
    $text | lines | each {|x| if ($x | str starts-with $"($key)=") { $"($key)=($value)" } else { $x } } | str join "\n"
    | $in + "\n"
    | save --force --raw $env_file
}

# Fill in a setting, if it is empty
def set_env [key: string, given: any, question: string, pattern: string] {
    if (read_env (settings) $key) != "" { return }
    write_env $key (value $given $question $pattern)
}

# Fill in where alerts go. Both are asked for before either is written: with only one, neither machine starts
# What is there already is kept, unless it is to be replaced
def set_ntfy [url: any, token: any, --replace] {
    let old = if $replace {
        {url: "", token: ""}
    } else {
        {url: (read_env (settings) NTFY_URL), token: (read_env (settings) NTFY_TOKEN)}
    }
    # compose would read $ and quotes as its own
    let address = (topic_scheme) + r#'://[^\s"'$#\\]+'#
    let topic = "The ntfy topic for alerts, e.g. https://ntfy.sh/my-topic (http needs NTFY_ALLOW_HTTP=true in .env)"
    # a token with no topic is a mistake, and not a choice to send none
    let optional = $token == null and $old.token == ""
    let new_url = if $old.url != "" {
        $old.url
    } else if not $optional {
        value $url $topic $"^($address)$"
    } else if $url == null and not $replace and not (is-terminal --stdin) {
        ""
    } else {
        value $url $"($topic), or nothing to send none" $"^\(($address)\)?$"
    }
    let new_token = if $new_url == "" {
        print "This machine will send no alerts."
        ""
    } else if $old.token != "" {
        $old.token
    } else {
        value $token "The token for that topic" '^[A-Za-z0-9_.~+/=-]+$'
    }
    write_env NTFY_URL $new_url
    write_env NTFY_TOKEN $new_token
}


#======================================================================================================================
# Questions
#======================================================================================================================

# Use the value that was given, or ask for it until the answer is right
def value [given: any, question: string, pattern: string, --not: string]: nothing -> string {
    if $given != null {
        let given = $given | into string | str trim
        if $given !~ $pattern or $given == $not { stop $"'($given)' is not right for: ($question)" }
        return $given
    }
    if not (is-terminal --stdin) { stop $"Still needed: ($question). To be asked for it, use docker run -it." }
    mut answer = input $"($question): " | str trim
    while $answer !~ $pattern or $answer == $not {
        print (if $answer == $not {
            "That is this machine's own key. It needs the other machine's."
        } else {
            "That doesn't look right. Please try again."
        })
        $answer = input $"($question): " | str trim
    }
    $answer
}

def stop [why: string] {
    print --stderr $why
    exit 1
}

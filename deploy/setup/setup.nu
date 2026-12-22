# Makes and checks the files that Rivendell needs on each machine. /data/rivendell is mounted at /rivendell.
#
# It never replaces a key or a value that is already there, so every command can be run again.

const root = "/rivendell"
const tunnel = "/rivendell/v/wg/wg-rivendell.conf"
const keys = "/rivendell/v/keys"
const named = "/rivendell/named.conf"
const env_file = "/rivendell/.env"
const zones_conf = "/rivendell/v/bind/zones.conf"

const octet = '(25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)'
const wg_key = '^[A-Za-z0-9+/]{42}[AEIMQUYcgkosw048]=$'
const key_name = '(?i)^[a-z0-9_]([a-z0-9_-]*[a-z0-9])?(\.[a-z0-9_]([a-z0-9_-]*[a-z0-9])?)*$'
const zone_name = '^([a-z0-9]([a-z0-9-]*[a-z0-9])?\.)+[a-z0-9-]+$'

# Show what the commands do
def main [] {
    print "Makes and checks the files that Rivendell needs."
    print ""
    print "  home                        make the files at home"
    print "  remote                      make the files on the remote machine"
    print "  provider hetzner ZONE       set up Hetzner, and show what to enter in Rivendell and at Hetzner"
    print "  provider hurricane ZONE     the same for Hurricane Electric"
    print "  provider NAME               at home: make a key with this name for any other provider, or show it again"
    print "  provider ADDRESS,ADDRESS    on the remote: let any other provider in"
    print "  check                       look for anything that is wrong, and say what to do about it"
    print "  upgrade                     replace the files with this version's, and keep every key and setting"
    print ""
    print "Run each as ./rivendell COMMAND, in /data/rivendell. The steps are in"
    print "https://github.com/bfren/rivendell/blob/main/deploy/README.md"
}

# What each provider needs. Hetzner names the key itself, and Hurricane Electric wants a name that nobody else has.
const providers = {
    hetzner: {
        title: "Hetzner"
        names: [ns1.first-ns.de robotns2.second-ns.de robotns3.second-ns.com]
        addresses: ["213.239.242.238" "213.133.100.103" "193.47.99.3"]
        transfers: ["213.239.242.238" "213.133.100.103" "193.47.99.3"]
        notifies: ["213.239.242.238" "213.133.100.103" "193.47.99.3"]
    }
    hurricane: {
        title: "Hurricane Electric"
        names: [ns1.he.net ns2.he.net ns3.he.net ns4.he.net ns5.he.net]
        addresses: ["216.218.130.2" "216.218.131.2" "216.218.132.2" "216.66.1.2" "216.66.80.18"]
        transfers: ["216.218.133.2"]
        notifies: ["216.218.130.2"]
    }
}

# Make the files at home
def "main home" [
    --remote-key: string    # The remote's public key
    --remote-ip: string     # The remote's public IPv4 address
] {
    need_root
    if ($env_file | path exists) { stop "This folder has the remote's files in it. Run 'remote' here, not 'home'." }

    for file in [docker-compose.yml named.conf rivendell.nft] { add_file $"primary/($file)" $file "644" }
    add_file rivendell rivendell "755"
    folders [v v/keys v/named] "0:0" "755"
    folders [v/data v/bind] "1000:1000" "755"
    make_key rndc-key
    for file in (glob $"($keys)/*.key") { protect $file }
    let public = tunnel_key "home.conf.example" "<home-private>"

    print $"\nHome's public key, for the remote:  ($public)\n"
    fill "<remote-public>" $remote_key "The remote's public key, which 'remote' prints" $wg_key --not $public
    fill "<remote-ipv4>" $remote_ip "The remote's public IPv4 address" (ip_pattern)
    print "\nHome's files are ready."
}

# Make the files on the remote machine
def "main remote" [
    --home-key: string      # Home's public key
    --own-ip: string        # This machine's own IPv4 address
    --zone: string          # The first zone, which the relay uses to check that home answers
    --ntfy-url: string      # The ntfy topic for alerts
    --ntfy-token: string    # The token for that topic
] {
    need_root
    if ($named | path exists) { stop "This folder has home's files in it. Run 'home' here, not 'remote'." }

    add_file "relay/docker-compose.yml" "docker-compose.yml" "644"
    add_file "relay/.env.example" ".env" "600"
    add_file rivendell rivendell "755"
    folders [v] "0:0" "755"
    let public = tunnel_key "relay.conf.example" "<remote-private>"

    print $"\nThe remote's public key, for home:  ($public)\n"
    fill "<home-public>" $home_key "Home's public key, which 'home' prints" $wg_key --not $public
    let own = if $own_ip != null { $own_ip } else { own_address }
    set_env RELAY_IP $own "This machine's own IPv4 address, as 'ip addr' shows it" (ip_pattern)
    set_env CANARY_ZONE $zone "The first zone, e.g. example.com" $zone_name
    # compose would read $ and quotes as its own
    let topic = "The ntfy topic for alerts, e.g. https://ntfy.sh/my-topic"
    set_env NTFY_URL $ntfy_url $topic `^https?://[^\s"'$#\\]+$`
    set_env NTFY_TOKEN $ntfy_token "The token for that topic" '^[A-Za-z0-9_.~+/=-]+$'

    print "\nThe remote's files are ready. These must reach this machine from the internet:"
    print "  UDP 51820, and TCP and UDP 53"
    print $"Its own address is (read_env (open --raw $env_file) RELAY_IP). If its public one is different, it is behind"
    print "NAT, so forward those ports to it as well as allowing them in the cloud provider's firewall."
}

# Set a provider up, on the machine that this runs on
def "main provider" [
    provider?: string   # hetzner or hurricane, or for another, its key's name at home, and its addresses on the remote
    zone?: string       # The zone that it will serve
] {
    need_root
    if not (is_home) {
        let question = "hetzner, hurricane, or the addresses that it transfers from and takes NOTIFY at"
        let provider = value $provider $question $"^\(hetzner|hurricane|(ip_text)\(\\s*,\\s*(ip_text)\)*)$"
        let ips = if $provider in $providers {
            let it = $providers | get $provider
            $it.transfers ++ $it.notifies
        } else {
            $provider | split row "," | str trim
        }
        write_env SECONDARIES (secondaries | append $ips | uniq | str join ",")
        print $"The relay lets these in: (secondaries | str join ', ')"
        return
    }

    let old = open --raw $named
    if $old =~ 'acl "secondaries"' { stop "These files are from an older version. Run ./rivendell upgrade first." }
    # BIND ignores case in a key's name, and two files whose names differ only by case would define one key twice
    let provider = value $provider "hetzner, hurricane, or a name for another provider's key" $key_name | str lowercase
    if $provider not-in $providers {
        if $provider in [rndc rndc-key] { stop $"'($provider)' is the key that controls BIND. Use another name." }
        make_key $provider
        show_key $provider
        return
    }

    let it = $providers | get $provider
    let zone = value $zone "The zone that it will serve, e.g. example.com" $zone_name
    let remote = open --raw $tunnel | parse --regex '(?m)^\s*Endpoint\s*=\s*(?<ip>[0-9.]+):' | get --optional 0.ip
    if $remote == null { stop "v/wg/wg-rivendell.conf has no Endpoint yet. Run 'home' again." }
    let name = if $provider == "hetzner" { $"($zone).($remote)" } else { unique_name $zone }
    make_key $name

    print $"\n== In Rivendell, under Providers: add this, or edit it if it is there"
    # a provider in Rivendell has one key, and these two want a different one for each zone
    print $"Name:                  ($it.title) for ($zone)"
    print $"Nameserver names:      ($it.names | str join ' ')"
    print $"Nameserver addresses:  ($it.addresses | str join ' ')"
    print $"Transfer addresses:    ($it.transfers | str join ' ')"
    print $"Notify addresses:      ($it.notifies | str join ' ')"
    print $"TSIG key name:         ($name)"
    print $"\nThen add ($zone), or edit it, and choose this provider for it. Do that before the next part."
    print $"\n== At ($it.title): add ($zone) as a secondary \(slave) zone"
    print $"Primary \(master):      ($remote), port 53"
    show_key $name
    if $provider == "hetzner" { print "Hetzner doesn't ask for the key's name, because it always uses that one." }
}

# The name made for this zone before, or a new one
def unique_name [zone: string]: nothing -> string {
    let made = glob $"($keys)/*.($zone).key" | path basename | str replace --regex '\.key$' ""
    let made = $made | where $it =~ '^[0-9a-f]{8}-[0-9a-f-]{27}\.'
    # the names for a subdomain end with this zone as well
    let made = $made | where ($it | str substring 37..) == $zone
    if ($made | is-empty) { $"(random uuid).($zone)" } else { $made | first }
}

def show_key [name: string] {
    let secret = open --raw $"($keys)/($name).key" | parse --regex 'secret "(?<secret>[^"]+)"' | get 0.secret
    print $"TSIG key name:         ($name)"
    print "TSIG algorithm:        hmac-sha256"
    print $"TSIG secret:           ($secret)"
}

# Look for mistakes in the files
def "main check" [] {
    need_root
    let problems = if (is_home) { check_home } else { check_remote }
    if ($problems | is-empty) {
        print "ok:      the files are right"
        return
    }
    for problem in $problems { print $"PROBLEM: ($problem)" }
    exit 1
}

# Replace the files with this version's, and keep the keys and settings
def "main upgrade" [] {
    need_root
    let at_home = is_home
    let from = if $at_home { "primary" } else { "relay" }
    for file in (if $at_home { [docker-compose.yml named.conf rivendell.nft] } else { [docker-compose.yml] }) {
        replace $file (open --raw $"/setup/($from)/($file)")
    }
    replace rivendell (open --raw /setup/rivendell)
    # 0.1.0 used this name, and Docker would choose it over docker-compose.yml
    let before = $root | path join compose.yml
    if ($before | path exists) {
        ^mv $before $"($before).old"
        print "Moved compose.yml to compose.yml.old, because docker-compose.yml takes its place."
    }

    if $at_home {
        let text = open --raw $tunnel
        let values = {
            "<home-private>": '(?m)^\s*PrivateKey\s*=\s*(?<it>\S+)'
            "<remote-public>": '(?m)^\s*PublicKey\s*=\s*(?<it>\S+)'
            "<remote-ipv4>": '(?m)^\s*Endpoint\s*=\s*(?<it>\S+):\d+'
        }
        let example = open --raw /setup/wireguard/home.conf.example
        let new = $values | transpose gap pattern | reduce --fold $example {|x, conf|
            let it = $text | parse --regex $x.pattern | get --optional 0.it
            if $it == null { stop $"v/wg/wg-rivendell.conf has no value for ($x.gap). Run 'home' again." }
            $conf | str replace $x.gap $it
        }
        replace "v/wg/wg-rivendell.conf" $new
    } else {
        let mine = env_keys (open --raw $env_file)
        for key in (env_keys (open --raw /setup/relay/.env.example) | where $it not-in $mine) {
            print $"Add ($key) to .env. This says what it is:"
            print "  https://github.com/bfren/rivendell/blob/main/deploy/relay/.env.example"
        }
    }
    print "\nTo start the new version: docker compose pull && docker compose up -d --wait && ./rivendell check"
}

# Replace a file if it differs, and keep the old one beside it
def replace [file: string, text: string] {
    let path = $root | path join $file
    if not ($path | path exists) {
        let owner = ^stat -c "%u:%g" $root | split row ":"
        ^install -m (if $file == "rivendell" { "755" } else { "644" }) -o $owner.0 -g $owner.1 /dev/null $path
        $text | save --force --raw $path
        print $"Made ($file)."
        return
    }
    if (open --raw $path | into string) == $text { return }
    ^cp -p $path $"($path).old"
    $text | save --force --raw $path
    print $"Replaced ($file). The one that was here is now ($file).old."
}


#======================================================================================================================
# Checks
#======================================================================================================================

def check_home []: nothing -> list<string> {
    mut found = check_tunnel
    for file in [docker-compose.yml named.conf rivendell.nft] {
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
    let elsewhere = [v/keys v/named src] | each {|x| [-not -path $"($root)/($x)/*"] } | flatten
    let astray = ^find $root -name "*.key" ...$elsewhere
    for file in ($astray | lines) {
        $found ++= [$"($file | path relative-to $root) is in the wrong place. Keys go in v/keys."]
    }
    if not ($named | path exists) or not ($tunnel | path exists) { return $found }

    # named-checkconf says nothing about a missing key that is used only for transfers
    let made = (
        glob $"($keys)/*.key"
        | each {|x| open --raw $x | parse --regex 'key "(?<name>[^"]+)"' | get name }
        | flatten
        | str lowercase
    )
    let zones = if ($zones_conf | path exists) { open --raw $zones_conf } else { "" }
    let used = $zones | parse --regex 'key "(?<name>[^"]+)"' | get name | uniq
    for name in ($used | where ($it | str lowercase) not-in $made) {
        $found ++= [$"A zone uses the key ($name), which is not in v/keys. BIND refuses every change until it is."]
    }

    # before the app first starts there are no zones to include
    let conf = open --raw $named
    let test = mktemp --tmpdir
    let include = '(?m)^include .*zones\.conf.*$'
    let now = if $zones != "" { $conf } else { $conf | str replace --regex $include "" }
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
    let settings = open --raw $env_file
    for key in [RELAY_IP SECONDARIES CANARY_ZONE NTFY_URL NTFY_TOKEN] {
        if (read_env $settings $key) == "" { $found ++= [$"($key) in .env is empty. Run 'remote' again."] }
    }
    for ip in (secondaries | where $it !~ (ip_pattern)) {
        $found ++= [$"'($ip)' in SECONDARIES in .env is not an IPv4 address."]
    }
    let allowed = open --raw $tunnel | parse --regex '(?m)^\s*AllowedIPs\s*=\s*(?<ips>.*?)\s*$' | get --optional 0.ips
    if $allowed != "10.18.7.2/32" {
        $found ++= ["AllowedIPs in v/wg/wg-rivendell.conf must be 10.18.7.2/32 on the remote."]
    }
    let own = read_env $settings RELAY_IP
    let here = ^ip -4 -o addr | parse --regex 'inet (?<ip>[0-9.]+)' | get ip
    if $own != "" and (own_address) != null and $own not-in $here {
        $found ++= [$"RELAY_IP in .env is ($own), but this machine's own address is (own_address). Use that one."]
    }
    print $"The relay lets these in: (secondaries | str join ', ')"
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
    if not ($root | path exists) { stop "Mount the folder for Rivendell: -v /data/rivendell:/rivendell" }
}

def is_home []: nothing -> bool {
    if ($named | path exists) { return true }
    if ($env_file | path exists) { return false }
    stop "There are no Rivendell files here yet. Run 'home' or 'remote' first."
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

# Make a TSIG key, unless there is one already, and let only root and BIND read it
def make_key [name: string] {
    let file = if $name == "rndc-key" { "rndc.key" } else { $"($name).key" }
    let path = $keys | path join $file
    if ($path | path exists) {
        print $"Keeping v/keys/($file)."
        protect $path
        return
    }
    let key = ^tsig-keygen -a hmac-sha256 $name
    ^install -m 640 -o 0 -g 1000 /dev/null $path
    $"($key)\n" | save --force --raw $path
    print $"Made v/keys/($file)."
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

def secondaries []: nothing -> list<string> {
    read_env (open --raw $env_file) SECONDARIES | split row "," | str trim | where $it != ""
}

def env_keys [text: string]: nothing -> list<string> {
    $text | parse --regex '(?m)^(?<key>[A-Z_]+)=' | get key
}

def read_env [text: string, key: string]: nothing -> string {
    $text
    | lines
    | where ($it | str starts-with $"($key)=")
    | get --optional 0
    | default ""
    | str substring (($key | str length) + 1)..
    | str trim
}

def write_env [key: string, value: string] {
    let text = open --raw $env_file
    if $key not-in (env_keys $text) { stop $"There is no ($key) in .env." }
    $text | lines | each {|x| if ($x | str starts-with $"($key)=") { $"($key)=($value)" } else { $x } } | str join "\n"
    | $in + "\n"
    | save --force --raw $env_file
}

# Fill in a setting, if it is empty
def set_env [key: string, given: any, question: string, pattern: string] {
    if (read_env (open --raw $env_file) $key) != "" { return }
    write_env $key (value $given $question $pattern)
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

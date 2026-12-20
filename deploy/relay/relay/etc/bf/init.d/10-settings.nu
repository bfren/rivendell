use bf
bf env load

const octet = '(25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)'

# Check the settings, then write those that the firewall uses to a file that it includes
def main [] {
    # a missing setting is an error here, and not when home first goes down
    for key in [CANARY_ZONE NTFY_URL NTFY_TOKEN] { bf env --no-prefix $key | ignore }

    let secondaries = bf env --no-prefix SECONDARIES | split row "," | str trim
    let home = bf env --no-prefix HOME_TUNNEL_IP
    let port = bf env --no-prefix HOME_PORT | into string

    # nft would look a name up, and accept a range
    for ip in ($secondaries | append $home) {
        if $ip !~ $"^($octet)\(\\.($octet)\){3}$" { bf write error $"'($ip)' is not an IPv4 address." }
    }
    if $port !~ '^[1-9]\d{0,4}$' or ($port | into int) > 65535 { bf write error $"'($port)' is not a port." }

    [
        $"define secondaries = { ($secondaries | str join ', ') }"
        $"define home = ($home)"
        $"define home_port = ($port)"
        ""
    ] | str join (char newline) | save --force /etc/rivendell/settings.nft
    return
}

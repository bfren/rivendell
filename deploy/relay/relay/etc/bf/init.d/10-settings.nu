use bf
use rivendell.nu
bf env load

const octet = '(25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)'

# Check the settings, then write those that the firewall uses to a file that it includes
def main [] {
    # both empty is a choice to have no alerts, but only one is a mistake: say so here, and not when home first goes down
    let set = [NTFY_URL NTFY_TOKEN] | where {|x| bf env --no-prefix --safe $x | is-not-empty }
    if ($set | length) == 1 { bf write error "NTFY_URL and NTFY_TOKEN must both be set, or neither." }
    if ($set | length) == 2 and (rivendell alerts refused) != null { bf write error $"(rivendell alerts refused)." }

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

    # what home is told that the relay lets in. It can't change this, or anyone who got into home could open the firewall
    # (#254)
    $secondaries | str join "," | save --force /srv/address/secondaries
    return
}

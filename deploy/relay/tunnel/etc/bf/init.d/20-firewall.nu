use bf
bf env load

# Load the firewall before the tunnel starts. If this fails the container stops, so nothing is ever let through without it
def main [] {
    bf write "Loading the firewall."
    { ^nft -f /etc/rivendell/rivendell.nft } | bf handle
    return
}

use bf

# The tunnel is up and the firewall is loaded. At home, BIND and the app start only once this passes
def main [] {
    { ^wg show wg-rivendell } | bf handle -I
    { ^nft list table inet rivendell } | bf handle -I
}

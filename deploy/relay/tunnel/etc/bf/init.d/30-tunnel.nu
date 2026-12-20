use bf
bf env load

# Start the tunnel
def main [] {
    bf write "Starting the tunnel."
    { ^wg-quick up wg-rivendell } | bf handle
    return
}

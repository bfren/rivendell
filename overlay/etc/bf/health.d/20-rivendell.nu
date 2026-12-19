use bf

# Every other page answers 401 without the proxy's header
def main [] { "http://localhost:8080/healthz" | bf http test | if not $in { exit 1 } }

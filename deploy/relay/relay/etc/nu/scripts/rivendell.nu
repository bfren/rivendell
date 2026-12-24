use bf

# Whether there is somewhere to send alerts. 10-settings.nu refuses only one of the two settings
export def "alerts are-set" []: nothing -> bool { bf env --no-prefix --safe NTFY_URL | is-not-empty }

# Why the topic can't be used, or nothing if it can. Over plain http the token goes unencrypted with every alert, so
# that needs NTFY_ALLOW_HTTP=true, and anything but http and https is always refused (#153). Never has the topic in it
export def "alerts refused" []: nothing -> any {
    let scheme = if (bf env --no-prefix --safe NTFY_ALLOW_HTTP) == "true" { "https?" } else { "https" }
    if (bf env --no-prefix NTFY_URL) =~ ("(?i)^" + $scheme + '://\S') { return null }
    "NTFY_URL must be an https address, or http with NTFY_ALLOW_HTTP=true"
}

# Send an alert to ntfy, and return 'sent', 'unset' if there is nowhere to send it, or why it couldn't be sent. Relay.cs
# reads these, and they never have the topic or token in them
export def "alerts send" [text: string]: nothing -> string {
    if not (alerts are-set) { return "unset" }
    # 10-settings.nu stops the relay on one of these, so this is only reached if that is ever taken away
    let refused = alerts refused
    if $refused != null { return $refused }
    let headers = {Authorization: $"Bearer (bf env --no-prefix NTFY_TOKEN)", Title: "Rivendell"}
    let status = try {
        # a redirected POST can become a GET, which would look as if it had been sent
        http post --max-time 10sec --headers $headers --full --allow-errors --redirect-mode manual (
            bf env --no-prefix NTFY_URL
        ) $text | get status
    } catch { null }
    # with --allow-errors, no answer is not an error, but has no status
    if $status == null { return "ntfy could not be reached" }
    if $status in 200..299 { "sent" } else { $"ntfy answered ($status)" }
}

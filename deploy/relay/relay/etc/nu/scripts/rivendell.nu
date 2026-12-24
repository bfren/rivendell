use bf

# Whether there is somewhere to send alerts. 10-settings.nu refuses only one of the two settings
export def "alerts are-set" []: nothing -> bool { bf env --no-prefix --safe NTFY_URL | is-not-empty }

# Send an alert to ntfy, and return 'sent', 'unset' if there is nowhere to send it, or why it couldn't be sent. Relay.cs
# reads these, and they never have the topic or token in them
export def "alerts send" [text: string]: nothing -> string {
    if not (alerts are-set) { return "unset" }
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

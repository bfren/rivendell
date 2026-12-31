// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using Rivendell.Bind;
using Wrap;

namespace Rivendell.App;

/// <summary>
/// Settings supplied by the host.
/// </summary>
/// <param name="ConnectionString">The SQLite connection string.</param>
/// <param name="BindDirectory">
/// The full path of the directory shared with BIND, for the zone files and <c>zones.conf</c>.
/// </param>
/// <param name="HomeServer">Where home BIND answers DNS queries, for the status checks.</param>
/// <param name="Relay">Where the relay says which address home has, inside the tunnel.</param>
/// <param name="PrimaryAddress">
/// The remote's public IPv4 address, which the providers copy zones from, or <c>None</c> if it has not been set.
/// </param>
/// <param name="KeysDirectory">Where the keys are that were made before Rivendell made them itself (#69).</param>
/// <param name="Ntfy">Where to send alerts, or <c>None</c> to send none.</param>
/// <param name="BindAlertAfter">How long BIND can be behind before an alert is sent.</param>
/// <param name="BackupDirectory">Where the backups are, of which the app can read only the names and reasons.</param>
/// <param name="BackupKeepFor">How long backups are kept, which the app only shows.</param>
public sealed record Settings(
	string ConnectionString,
	string BindDirectory,
	IPEndPoint HomeServer,
	Uri Relay,
	Maybe<IPAddress> PrimaryAddress,
	string KeysDirectory,
	Maybe<NtfyTopic> Ntfy,
	TimeSpan BindAlertAfter,
	string BackupDirectory,
	TimeSpan BackupKeepFor);

// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;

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
public sealed record Settings(string ConnectionString, string BindDirectory, IPEndPoint HomeServer, Uri Relay);

// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.App;

/// <summary>
/// Settings supplied by the host.
/// </summary>
/// <param name="ConnectionString">The SQLite connection string.</param>
/// <param name="BindDirectory">
/// The full path of the directory shared with BIND, for the zone files and <c>zones.conf</c>.
/// </param>
public sealed record Settings(string ConnectionString, string BindDirectory);

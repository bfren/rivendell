// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Bind;
using Rivendell.Data;

namespace Rivendell.App;

/// <summary>
/// Builds handler dependencies from the real effects.
/// </summary>
public static class Deps
{
	public static StatusDeps ForStatus(Settings settings) =>
		new(
			SqliteVersion: ct => Db.VersionAsync(settings.ConnectionString, ct),
			DigVersion: Tools.DigVersionAsync,
			Now: () => DateTimeOffset.UtcNow);
}

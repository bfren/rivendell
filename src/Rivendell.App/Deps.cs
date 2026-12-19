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
	/// <summary>
	/// Return the dependencies of <see cref="GetStatus"/>: the real SQLite database, <c>dig</c> and the system clock.
	/// </summary>
	/// <param name="settings">App settings, for the database connection string.</param>
	/// <returns>Functions that run each effect when called.</returns>
	public static StatusDeps ForStatus(Settings settings) =>
		new(
			SqliteVersion: ct => Db.VersionAsync(settings.ConnectionString, ct),
			DigVersion: Tools.DigVersionAsync,
			Now: () => DateTimeOffset.UtcNow);
}

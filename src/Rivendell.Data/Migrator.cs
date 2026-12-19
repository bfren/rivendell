// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Wrap;

namespace Rivendell.Data;

/// <summary>
/// Brings the database schema up to date. SQLite keeps the number of the last migration that ran in the database
/// file, as <c>user_version</c>.
/// </summary>
public static class Migrator
{
	/// <summary>
	/// Run the migrations that have not run yet, creating the database if there is none. Call once at start-up.
	/// </summary>
	/// <param name="connectionString">The SQLite connection string.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The version the database is now at, or a failure if a migration failed or the database was made by a newer
	/// version of the app. A migration that fails changes nothing, but those before it are kept.
	/// </returns>
	public static Task<Result<int>> MigrateAsync(string connectionString, CancellationToken ct) =>
		MigrateAsync(connectionString, Migrations.All, ct);

	/// <summary>
	/// Run those of the given migrations that have not run yet.
	/// </summary>
	/// <param name="connectionString">The SQLite connection string.</param>
	/// <param name="migrations">The migrations, in order.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>As for <see cref="MigrateAsync(string, CancellationToken)"/>.</returns>
	internal static async Task<Result<int>> MigrateAsync(
		string connectionString,
		ImmutableArray<Migration> migrations,
		CancellationToken ct)
	{
		if (await Db.UseWalAsync(connectionString, ct) is Failure notOpened)
		{
			return notOpened;
		}

		var latest = migrations[^1].Version;
		foreach (var migration in migrations)
		{
			if (await Db.WriteAsync(connectionString, tx => RunAsync(tx, migration, latest, ct), ct) is Failure failure)
			{
				return failure;
			}
		}

		return latest;
	}

	// reads the version in the same transaction, so two copies of the app starting together can't both run it
	private static async Task<Result<int>> RunAsync(
		SqliteTransaction tx,
		Migration migration,
		int latest,
		CancellationToken ct)
	{
		var current = await tx.ScalarAsync("PRAGMA user_version", ct);
		if (current > latest)
		{
			return R.Fail(
				"The database is at version {Current}, but this version of Rivendell only knows up to {Latest}",
				current,
				latest);
		}

		if (current >= migration.Version)
		{
			return migration.Version;
		}

		try
		{
			await tx.ExecuteAsync(migration.Sql, ct);

			// a PRAGMA can't take a parameter
			var version = migration.Version.ToString(CultureInfo.InvariantCulture);
			await tx.ExecuteAsync("PRAGMA user_version = " + version, ct);
			return migration.Version;
		}
		catch (SqliteException e)
		{
			return R.Fail("Migration {Version} ({Name}) failed: {Error}", migration.Version, migration.Name, e.Message);
		}
	}
}

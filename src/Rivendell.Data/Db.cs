// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Globalization;
using Microsoft.Data.Sqlite;
using Wrap;

namespace Rivendell.Data;

/// <summary>
/// SQLite access: plain ADO.NET with hand-written mapping (no reflection, AOT-safe).
/// </summary>
public static class Db
{
	/// <summary>
	/// Initialises the bundled native SQLite library explicitly, so nothing relies on
	/// reflection to find it. Call once at start-up.
	/// </summary>
	public static void Init() =>
		SQLitePCL.Batteries_V2.Init();

	/// <summary>
	/// Let only the app's own user read the database, because it holds the secrets of the providers' keys (#69). Call
	/// before anything opens it: SQLite gives its other files the same mode. This does nothing on Windows.
	/// </summary>
	/// <param name="connectionString">The SQLite connection string.</param>
	/// <returns>True, or a failure if a file's mode can't be set.</returns>
	public static Result<bool> Protect(string connectionString) =>
		R.Try(() =>
		{
			if (OperatingSystem.IsWindows())
			{
				return true;
			}

			const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
			var path = new SqliteConnectionStringBuilder(connectionString).DataSource;
			using (new FileStream(
				path,
				new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, UnixCreateMode = mode }))
			{
			}

			foreach (var file in new[] { path, path + "-wal", path + "-shm" }.Where(File.Exists))
			{
				File.SetUnixFileMode(file, mode);
			}

			return true;
		});

	/// <summary>
	/// The SQLite library version — proves the native library loads.
	/// </summary>
	public static async Task<Result<string>> VersionAsync(string connectionString, CancellationToken ct)
	{
		try
		{
			await using var connection = new SqliteConnection(connectionString);
			await connection.OpenAsync(ct);

			await using var command = connection.CreateCommand();
			command.CommandText = "select sqlite_version();";

			return Convert.ToString(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) ?? string.Empty;
		}
		catch (SqliteException e)
		{
			return R.Fail("SQLite error: " + e.Message);
		}
	}

	/// <summary>
	/// Run a function in a transaction for reading, so everything it reads is from the same moment.
	/// </summary>
	/// <typeparam name="T">The value type.</typeparam>
	/// <param name="connectionString">The SQLite connection string.</param>
	/// <param name="f">The function.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The function's result, or a failure if it or the database threw an exception.</returns>
	public static Task<Result<T>> ReadAsync<T>(
		string connectionString,
		Func<SqliteTransaction, Task<Result<T>>> f,
		CancellationToken ct) =>
		RunAsync(connectionString, deferred: true, f, ct);

	/// <summary>
	/// Run a function in a transaction for writing. Commit if it returns a value, and roll back if it returns a
	/// failure or throws.
	/// </summary>
	/// <remarks>
	/// Other writers wait until it finishes. The function can do other work that must succeed before the commit, such
	/// as putting a zone file in place, but the commit itself can still fail after that.
	/// </remarks>
	/// <typeparam name="T">The value type.</typeparam>
	/// <param name="connectionString">The SQLite connection string.</param>
	/// <param name="f">The function.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The function's result, or a failure if it or the database threw an exception. After any failure, nothing was
	/// saved.
	/// </returns>
	public static Task<Result<T>> WriteAsync<T>(
		string connectionString,
		Func<SqliteTransaction, Task<Result<T>>> f,
		CancellationToken ct) =>
		RunAsync(connectionString, deferred: false, f, ct);

	/// <summary>
	/// Switch the database to write-ahead logging, so reading never waits for writing. The database file keeps the
	/// setting, which can't be changed in a transaction.
	/// </summary>
	/// <param name="connectionString">The SQLite connection string.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The journal mode now in use, or a failure if the database can't be opened.</returns>
	internal static Task<Result<string>> UseWalAsync(string connectionString, CancellationToken ct) =>
		R.TryAsync(async () =>
		{
			await using var db = await OpenAsync(connectionString, ct);
			await using var command = db.CreateCommand();
			command.CommandText = "PRAGMA journal_mode = WAL";

			return Convert.ToString(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) ?? string.Empty;
		});

	private static Task<Result<T>> RunAsync<T>(
		string connectionString,
		bool deferred,
		Func<SqliteTransaction, Task<Result<T>>> f,
		CancellationToken ct) =>
		Sql.TryAsync(async () =>
		{
			await using var db = await OpenAsync(connectionString, ct);
			await using var tx = db.BeginTransaction(deferred);

			var result = await f(tx);
			if (result is Ok<T>)
			{
				await tx.CommitAsync(ct);
			}

			return result; // without a commit, disposing the transaction rolls it back
		});

	// foreign keys are set for each connection, and deleting a zone relies on them to delete its records
	private static async Task<SqliteConnection> OpenAsync(string connectionString, CancellationToken ct)
	{
		var settings = new SqliteConnectionStringBuilder(connectionString) { ForeignKeys = true };
		var db = new SqliteConnection(settings.ToString());
		try
		{
			await db.OpenAsync(ct);
			return db;
		}
		catch
		{
			await db.DisposeAsync();
			throw;
		}
	}
}

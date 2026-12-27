// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Microsoft.Data.Sqlite;
using Rivendell.Domain;

namespace Rivendell.Data.Tests;

/// <summary>
/// A real SQLite database in a temporary folder, deleted when the test finishes.
/// </summary>
internal sealed class TestDb : IDisposable
{
	private readonly DirectoryInfo folder =
		Directory.CreateTempSubdirectory("rivendell-tests-");

	static TestDb() =>
		Db.Init();

	/// <summary>
	/// Gets the connection string. Pooling is off, so that nothing holds the file open when it is deleted.
	/// </summary>
	internal string ConnectionString =>
		$"Data Source={Path.Combine(folder.FullName, "test.db")};Pooling=False";

	internal static CancellationToken Ct =>
		TestContext.Current.CancellationToken;

	/// <summary>
	/// Create a database with every migration applied.
	/// </summary>
	internal static async Task<TestDb> CreateAsync()
	{
		var db = new TestDb();
		(await Migrator.MigrateAsync(db.ConnectionString, Ct)).AssertOk();
		return db;
	}

	internal Task<Result<T>> ReadAsync<T>(Func<SqliteTransaction, Task<Result<T>>> f) =>
		Db.ReadAsync(ConnectionString, f, Ct);

	internal Task<Result<T>> WriteAsync<T>(Func<SqliteTransaction, Task<Result<T>>> f) =>
		Db.WriteAsync(ConnectionString, f, Ct);

	/// <summary>
	/// Add a zone, whatever its ID, with its providers.
	/// </summary>
	internal Task<Zone> AddAsync(Zone zone, DateTimeOffset now = default) =>
		SaveAsync(zone with { Id = 0 }, now);

	/// <summary>
	/// Save a zone, after adding any of its providers that are not in the database yet.
	/// </summary>
	internal async Task<Zone> SaveAsync(Zone zone, DateTimeOffset now = default)
	{
		var known = (await ReadAsync(tx => ProviderStore.AllAsync(tx, Ct))).AssertOk();
		var providers = new List<ZoneProvider>();
		foreach (var chosen in zone.Providers)
		{
			var provider = chosen.Provider;
			providers.Add(chosen with
			{
				Provider = known.FirstOrDefault(x => x.Name == provider.Name)
					?? (await WriteAsync(tx => ProviderStore.SaveAsync(tx, provider with { Id = 0 }, Ct))).AssertOk(),
			});
		}

		var ready = zone with { Providers = [.. providers] };
		return (await WriteAsync(tx => ZoneStore.SaveAsync(tx, ready, now, Ct))).AssertOk();
	}

	internal async Task<Zone> LoadAsync(long id) =>
		(await ReadAsync(tx => ZoneStore.LoadAsync(tx, id, Ct))).AssertOk();

	internal async Task ExecuteAsync(string sql) =>
		(await WriteAsync(async tx => R.Wrap(await tx.ExecuteAsync(sql, Ct)))).AssertOk();

	internal async Task<long> ScalarAsync(string sql) =>
		(await ReadAsync(async tx => R.Wrap(await tx.ScalarAsync(sql, Ct)))).AssertOk();

	public void Dispose() =>
		folder.Delete(recursive: true);
}

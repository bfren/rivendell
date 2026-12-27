// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.Data.Tests;

public class MigratorTests
{
	private static readonly Migration AddA =
		new(1, "Add a", "CREATE TABLE a (x INTEGER)");

	private static readonly Migration AddB =
		new(2, "Add b", "CREATE TABLE b (x INTEGER)");

	[Fact]
	public void Migrations_Are_Numbered_From_One_With_No_Gaps()
	{
		Assert.Equal(Enumerable.Range(1, Migrations.All.Length), Migrations.All.Select(x => x.Version));
	}

	[Fact]
	public async Task Migrates_A_New_Database_And_Turns_On_Wal()
	{
		using var db = new TestDb();

		var result = await Migrator.MigrateAsync(db.ConnectionString, TestDb.Ct);

		Assert.Equal(Migrations.All.Length, result.AssertOk());
		Assert.Equal(Migrations.All.Length, await db.ScalarAsync("PRAGMA user_version"));
		Assert.Equal(1, await db.ScalarAsync("SELECT journal_mode = 'wal' FROM pragma_journal_mode"));
	}

	[Fact]
	public async Task Migrating_Again_Keeps_The_Data()
	{
		using var db = await TestDb.CreateAsync();
		await db.ExecuteAsync("INSERT INTO setting (key, value) VALUES ('home.ipv4', '192.0.2.1')");

		(await Migrator.MigrateAsync(db.ConnectionString, TestDb.Ct)).AssertOk();

		Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM setting"));
	}

	// the providers use these keys already, so a new name would stop them from copying the zone (#69)
	[Fact]
	public async Task A_Key_Moves_From_Its_Provider_To_Each_Zone_And_Keeps_Its_Name()
	{
		// Arrange: a database from before each zone had its own key
		using var db = new TestDb();
		(await Migrator.MigrateAsync(db.ConnectionString, Migrations.All[..2], TestDb.Ct)).AssertOk();
		await db.ExecuteAsync("""
			INSERT INTO provider (id, name, ns_names, ns_addresses, transfer_ips, notify_ips, tsig_key) VALUES
			    (1, 'Hetzner for example.com', '["ns1.first-ns.de."]', '[]', '[]', '[]', 'example.com.192.0.2.1'),
			    (2, 'HE', '["ns1.he.net."]', '[]', '[]', '[]', 'id.example.com'),
			    (3, 'Mine', '["ns1.example.net."]', '[]', '[]', '[]', 'my-key');
			INSERT INTO zone (id, name, serial, default_ttl, soa_rname, soa_refresh, soa_retry, soa_expire, soa_minimum,
			                  dnssec, created_at, updated_at)
			VALUES (1, 'example.com.', 1, 3600, 'hostmaster.example.com.', 3600, 600, 2419200, 300, 'off', '', '');
			INSERT INTO zone_provider (zone_id, provider_id, position) VALUES (1, 1, 0), (1, 2, 1), (1, 3, 2);
			""");

		// Act
		(await Migrator.MigrateAsync(db.ConnectionString, TestDb.Ct)).AssertOk();

		// Assert
		Assert.Equal(
			[
				(Domain.ProviderKind.Hetzner, new("example.com.192.0.2.1", M.None)),
				(Domain.ProviderKind.HurricaneElectric, new("id.example.com", M.None)),
				(Domain.ProviderKind.Other, new Domain.TsigKey("my-key", M.None)),
			],
			(await db.LoadAsync(1)).Providers.Select(x => (x.Provider.Kind, x.Key)));
	}

	// it would stop using its key, and be let in by its address alone, without anyone having chosen that (#215)
	[Fact]
	public async Task A_Provider_That_Is_There_Already_Still_Needs_A_Key()
	{
		// Arrange
		using var db = new TestDb();
		(await Migrator.MigrateAsync(db.ConnectionString, Migrations.All[..4], TestDb.Ct)).AssertOk();
		await db.ExecuteAsync("""
			INSERT INTO provider (id, name, ns_names, ns_addresses, transfer_ips, notify_ips)
			VALUES (1, 'Mine', '["ns1.example.net."]', '[]', '[]', '[]');
			""");

		// Act
		(await Migrator.MigrateAsync(db.ConnectionString, TestDb.Ct)).AssertOk();

		// Assert
		var provider = (await db.ReadAsync(tx => ProviderStore.LoadAsync(tx, 1, TestDb.Ct))).AssertOk();
		Assert.True(provider.SupportsTsig);
	}

	// making the table again must lose no provider, no zone's use of it and no key (#228)
	[Fact]
	public async Task Providers_And_The_Zones_That_Use_Them_Survive_The_New_Table()
	{
		// Arrange
		using var db = new TestDb();
		(await Migrator.MigrateAsync(db.ConnectionString, Migrations.All[..5], TestDb.Ct)).AssertOk();
		await db.ExecuteAsync("""
			INSERT INTO provider (id, name, ns_names, ns_addresses, transfer_ips, notify_ips, kind, supports_tsig) VALUES
			    (3, 'HE', '["ns1.he.net."]', '["192.0.2.1"]', '["192.0.2.2"]', '["192.0.2.3"]', 'hurricane', 1),
			    (7, 'Mine', '["ns1.example.net."]', '[]', '["192.0.2.4"]', '[]', 'other', 0);
			INSERT INTO zone (id, name, serial, default_ttl, soa_rname, soa_refresh, soa_retry, soa_expire, soa_minimum,
			                  dnssec, created_at, updated_at)
			VALUES (1, 'example.com.', 1, 3600, 'hostmaster.example.com.', 3600, 600, 2419200, 300, 'off', '', '');
			INSERT INTO zone_provider (zone_id, provider_id, position, tsig_key, tsig_secret)
			VALUES (1, 7, 0, '', NULL), (1, 3, 1, 'a-key', 'a+b/c=');
			""");

		// Act
		(await Migrator.MigrateAsync(db.ConnectionString, TestDb.Ct)).AssertOk();
		var after = await db.LoadAsync(1);

		// Assert
		Assert.Equal([7, 3], after.Providers.Select(x => x.Provider.Id));
		Assert.All(after.Providers, x => Assert.Empty(x.Omitted)); // or a zone would lose NS records (#249)
		Assert.Equal([Domain.TsigKey.NotMade, new("a-key", "a+b/c=")], after.Providers.Select(x => x.Key));
		Assert.Equal(
			[
				"7 Other Mine False ns1.example.net. 192.0.2.4",
				"3 HurricaneElectric HE True ns1.he.net. 192.0.2.1 192.0.2.2 192.0.2.3",
			],
			after.Providers.Select(x => Text(x.Provider)));
		Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM pragma_foreign_key_check"));

		static string Text(Domain.Provider x) =>
			string.Join(
				' ',
				[x.Id, x.Kind, x.Name, x.SupportsTsig, .. x.NsNames, .. x.NsAddresses, .. x.TransferIps, .. x.NotifyIps]);
	}

	// or the activity would say nothing about the time before it was added (#181)
	[Fact]
	public async Task The_Versions_That_Are_There_Already_Are_Copied_Into_The_Activity()
	{
		// Arrange: a database from before there was any activity
		using var db = new TestDb();
		(await Migrator.MigrateAsync(db.ConnectionString, Migrations.All[..3], TestDb.Ct)).AssertOk();
		await db.ExecuteAsync("""
			INSERT INTO zone (id, name, serial, default_ttl, soa_rname, soa_refresh, soa_retry, soa_expire, soa_minimum,
			                  dnssec, created_at, updated_at)
			VALUES (1, 'example.com.', 2, 3600, 'hostmaster.example.com.', 3600, 600, 2419200, 300, 'off', '', '');
			INSERT INTO snapshot (zone_id, serial, created_at, reason, records_json, zone_text) VALUES
			    (1, 1, '2026-12-19T12:00:00.0000000+00:00', 'import', '[]', ''),
			    (1, 2, '2026-12-20T12:00:00.0000000+00:00', 'ddns', '[]', '');
			""");

		// Act
		(await Migrator.MigrateAsync(db.ConnectionString, TestDb.Ct)).AssertOk();
		var latest = (await db.ReadAsync(tx => ActivityStore.LatestAsync(tx, 0, 10, TestDb.Ct))).AssertOk();

		// Assert
		var name = Domain.Tests.Zones.ExampleCom;
		Assert.Equal(
			[
				new(new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero), name, "New version with serial 2 (ddns)"),
				new ActivityEntry(new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero), name, "New version with serial 1 (import)"),
			],
			latest);
	}

	[Fact]
	public async Task Runs_Only_The_New_Migrations()
	{
		using var db = new TestDb();
		(await Migrator.MigrateAsync(db.ConnectionString, [AddA], TestDb.Ct)).AssertOk();

		// would fail if it ran AddA again, because the table exists
		var result = await Migrator.MigrateAsync(db.ConnectionString, [AddA, AddB], TestDb.Ct);

		Assert.Equal(2, result.AssertOk());
		Assert.Equal(2, await db.ScalarAsync("PRAGMA user_version"));
	}

	[Fact]
	public async Task A_Failed_Migration_Changes_Nothing_And_Keeps_Those_Before_It()
	{
		using var db = new TestDb();
		var broken = AddB with { Sql = AddB.Sql + "; CREATE TABLE a (x INTEGER)" };

		var failure = (await Migrator.MigrateAsync(db.ConnectionString, [AddA, broken], TestDb.Ct)).AssertFailure();

		Assert.Contains("Migration 2 (Add b) failed", failure.ToString(), StringComparison.Ordinal);
		Assert.Equal(1, await db.ScalarAsync("PRAGMA user_version"));
		Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM sqlite_schema WHERE name IN ('a', 'b')"));

		Assert.Equal(2, (await Migrator.MigrateAsync(db.ConnectionString, [AddA, AddB], TestDb.Ct)).AssertOk());
	}

	[Fact]
	public async Task Refuses_A_Database_From_A_Newer_Version()
	{
		using var db = new TestDb();
		(await Migrator.MigrateAsync(db.ConnectionString, [AddA, AddB], TestDb.Ct)).AssertOk();

		var failure = (await Migrator.MigrateAsync(db.ConnectionString, [AddA], TestDb.Ct)).AssertFailure();

		Assert.Contains("The database is at version 2", failure.ToString(), StringComparison.Ordinal);
	}

	[Fact]
	public async Task Two_Copies_Starting_Together_Both_Succeed()
	{
		using var db = new TestDb();

		var results = await Task.WhenAll(
			Enumerable.Range(0, 4).Select(_ =>
				Task.Run(() => Migrator.MigrateAsync(db.ConnectionString, TestDb.Ct), TestDb.Ct)));

		Assert.All(results, x => x.AssertOk());
	}
}

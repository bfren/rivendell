// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Domain;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Data.Tests;

public class SnapshotStoreTests
{
	private static readonly DateTimeOffset Now =
		new(2026, 12, 19, 12, 0, 0, TimeSpan.FromHours(1));

	[Fact]
	public async Task Snapshots_Are_Listed_Newest_First()
	{
		using var db = await TestDb.CreateAsync();
		var zone = await db.AddAsync(With());
		var other = await db.AddAsync(With() with { Name = Name("another.example") });
		var first = await AddAsync(db, zone, "import");
		await AddAsync(db, other, "edit");
		var second = await AddAsync(db, zone with { Serial = zone.Serial + 1 }, "edit");

		var list = (await db.ReadAsync(tx => SnapshotStore.ListAsync(tx, zone.Id, TestDb.Ct))).AssertOk();

		Assert.Equal([second, first], list);
		Assert.Equal(new(first.Id, zone.Id, zone.Serial, Now, "import"), first);
	}

	// restoring them must add new records: the old IDs may belong to deleted records, which are never used again
	[Fact]
	public async Task Records_Come_Back_With_Their_Own_Negative_Ids()
	{
		using var db = await TestDb.CreateAsync();
		var zone = await db.AddAsync(With(
			Rec(-1, "@", "A", "192.0.2.1") with { Ddns = "home", Comment = "héllo" },
			Rec(-2, "@", "TXT", "\"a \\\"b\\\" \\\\ c\""),
			Rec(-3, "_443._tcp", "TLSA", "3 1 1 AABB")));
		var snapshot = await AddAsync(db, zone, "edit", "$ORIGIN example.com.\n");

		var content = (await LoadAsync(db, zone.Id, snapshot.Id)).AssertOk();

		Assert.Equal(snapshot, content.Snapshot);
		Assert.Equal("$ORIGIN example.com.\n", content.ZoneText);
		Assert.Equal([-1, -2, -3], content.Records.Select(x => x.Id));
		Assert.Equal(zone.Records, content.Records.Select((x, i) => x with { Id = zone.Records[i].Id }));

		var restored = await db.SaveAsync(zone with { Records = content.Records });
		Assert.Equal(3, (await db.LoadAsync(restored.Id)).Records.Length);
	}

	[Fact]
	public async Task Only_The_Records_Of_A_Zones_Latest_Snapshot_Can_Be_Replaced()
	{
		using var db = await TestDb.CreateAsync();
		var zone = await db.AddAsync(With(Rec(-1, "@", "A", "192.0.2.1")));
		var other = await db.AddAsync(With(Rec(-1, "@", "A", "192.0.2.1")) with { Name = Name("another.example") });
		var first = await AddAsync(db, zone, "import", "first");
		var latest = await AddAsync(db, zone, "edit", "latest");
		var others = await AddAsync(db, other, "edit", "other");
		var changed = zone with { Serial = 1, Records = [zone.Records[0] with { Comment = "new" }] };

		(await db.WriteAsync(tx => SnapshotStore.SetLatestRecordsAsync(tx, changed, TestDb.Ct))).AssertOk();

		var content = (await LoadAsync(db, zone.Id, latest.Id)).AssertOk();
		Assert.Equal((latest, "latest"), (content.Snapshot, content.ZoneText));
		Assert.Equal("new", content.Records[0].Comment);
		(await LoadAsync(db, zone.Id, first.Id)).AssertOk().Records[0].Comment.AssertNone();
		(await LoadAsync(db, other.Id, others.Id)).AssertOk().Records[0].Comment.AssertNone();
	}

	[Fact]
	public async Task One_Zone_Cannot_Load_Another_Zones_Snapshot()
	{
		using var db = await TestDb.CreateAsync();
		var zone = await db.AddAsync(With());
		var other = await db.AddAsync(With() with { Name = Name("another.example") });
		var snapshot = await AddAsync(db, zone, "edit");

		(await LoadAsync(db, other.Id, snapshot.Id)).AssertFailure().AssertKind(FailureKind.NotFound);
	}

	[Fact]
	public async Task A_Zone_That_Is_Not_Saved_Cannot_Have_A_Snapshot()
	{
		using var db = await TestDb.CreateAsync();

		(await db.WriteAsync(tx => SnapshotStore.AddAsync(tx, With(), "", "edit", Now, TestDb.Ct))).AssertFailure();
	}

	[Theory]
	[InlineData("not json")]
	[InlineData("null")]
	[InlineData("[null]")]
	[InlineData("""[{"name":"www","ttl":60,"type":"A"}]""")]
	[InlineData("""[{"name":"www","ttl":60,"type":"A","data":"999.0.2.1"}]""")]
	public async Task Records_That_Are_Not_Valid_Are_A_Failure(string json)
	{
		using var db = await TestDb.CreateAsync();
		var zone = await db.AddAsync(With());
		var snapshot = await AddAsync(db, zone, "edit");
		await db.ExecuteAsync($"UPDATE snapshot SET records_json = '{json}'");

		(await LoadAsync(db, zone.Id, snapshot.Id)).AssertFailure();
	}

	private static async Task<Snapshot> AddAsync(TestDb db, Zone zone, string reason, string text = "") =>
		(await db.WriteAsync(tx => SnapshotStore.AddAsync(tx, zone, text, reason, Now, TestDb.Ct))).AssertOk();

	private static Task<Result<SnapshotContent>> LoadAsync(TestDb db, long zoneId, long id) =>
		db.ReadAsync(tx => SnapshotStore.LoadAsync(tx, zoneId, id, TestDb.Ct));
}

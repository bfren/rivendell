// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Data.Tests;

public class ActivityStoreTests
{
	private static readonly DateTimeOffset Now =
		new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

	// by name, so that what happened to a zone can still be read after it is removed (#181)
	[Fact]
	public async Task The_Latest_Entries_Are_Listed_Newest_First_Even_Of_A_Removed_Zone()
	{
		// Arrange
		using var db = await TestDb.CreateAsync();
		var zone = await db.AddAsync(With());
		ActivityEntry[] entries =
		[
			new(Now, zone.Name, "first"),
			new(Now.AddMinutes(1), M.None, "second"),
			new(Now.AddMinutes(2), zone.Name, "third"),
		];

		// Act
		foreach (var entry in entries)
		{
			(await db.WriteAsync(tx => ActivityStore.AddAsync(tx, entry, TestDb.Ct))).AssertOk();
		}

		(await db.WriteAsync(tx => ZoneStore.DeleteAsync(tx, zone.Id, TestDb.Ct))).AssertOk();
		var latest = (await db.ReadAsync(tx => ActivityStore.LatestAsync(tx, 0, 2, TestDb.Ct))).AssertOk();
		var older = (await db.ReadAsync(tx => ActivityStore.LatestAsync(tx, 2, 2, TestDb.Ct))).AssertOk();

		// Assert
		Assert.Equal([entries[2], entries[1]], latest);
		Assert.Equal([entries[0]], older);
	}
}

// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Data.Tests;

public class PendingStoreTests
{
	// a removed zone must stay listed, because BIND has to be told about that too
	[Fact]
	public async Task A_Zone_Is_Listed_Once_Until_Cleared_Even_If_It_Is_Removed()
	{
		// Arrange
		using var db = await TestDb.CreateAsync();
		var zone = await db.AddAsync(With());

		// Act
		(await db.WriteAsync(tx => PendingStore.MarkAsync(tx, zone.Name, TestDb.Ct))).AssertOk();
		(await db.WriteAsync(tx => PendingStore.MarkAsync(tx, zone.Name, TestDb.Ct))).AssertOk();
		(await db.WriteAsync(tx => PendingStore.MarkAsync(tx, Name("another.example"), TestDb.Ct))).AssertOk();
		(await db.WriteAsync(tx => ZoneStore.DeleteAsync(tx, zone.Id, TestDb.Ct))).AssertOk();
		var marked = (await db.ReadAsync(tx => PendingStore.AllAsync(tx, TestDb.Ct))).AssertOk();
		(await db.WriteAsync(tx => PendingStore.ClearAsync(tx, zone.Name, TestDb.Ct))).AssertOk();
		var cleared = (await db.ReadAsync(tx => PendingStore.AllAsync(tx, TestDb.Ct))).AssertOk();

		// Assert
		Assert.Equal([Name("another.example"), ExampleCom], marked);
		Assert.Equal([Name("another.example")], cleared);
	}
}

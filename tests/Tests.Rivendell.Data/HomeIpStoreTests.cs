// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;

namespace Rivendell.Data.Tests;

public class HomeIpStoreTests
{
	[Fact]
	public async Task The_Last_Address_Is_Returned_And_Replaced()
	{
		// Arrange
		using var db = await TestDb.CreateAsync();
		var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

		// Act
		var first = await ReplaceAsync(db, "8.8.8.8", now);
		var second = await ReplaceAsync(db, "8.8.4.4", now.AddMinutes(1));
		var third = await ReplaceAsync(db, "8.8.4.4", now.AddMinutes(2));
		var last = (await db.WriteAsync(tx => HomeIpStore.LastAsync(tx, TestDb.Ct))).AssertOk();

		// Assert
		first.AssertNone();
		Assert.Equal("8.8.8.8", second.AssertSome().ToString());
		Assert.Equal("8.8.4.4", third.AssertSome().ToString());
		Assert.Equal("8.8.4.4", last.AssertSome().ToString());
		Assert.Equal(1, await db.ScalarAsync(
			"SELECT count(*) FROM setting WHERE key = 'home.ip.checked_at' AND value LIKE '2026-12-20T12:02:00%'"));
	}

	// otherwise it could never be replaced
	[Fact]
	public async Task A_Saved_Value_That_Is_Not_An_Address_Is_Ignored()
	{
		// Arrange
		using var db = await TestDb.CreateAsync();
		await db.ExecuteAsync("INSERT INTO setting (key, value) VALUES ('home.ipv4', 'x')");

		// Act
		var last = await ReplaceAsync(db, "8.8.8.8", default);

		// Assert
		last.AssertNone();
	}

	private static async Task<Maybe<IPAddress>> ReplaceAsync(TestDb db, string address, DateTimeOffset now) =>
		(await db.WriteAsync(tx => HomeIpStore.ReplaceAsync(tx, IPAddress.Parse(address), now, TestDb.Ct))).AssertOk();
}

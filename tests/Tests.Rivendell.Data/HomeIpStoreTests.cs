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
		Assert.Equal(new(IPAddress.Parse("8.8.4.4"), now.AddMinutes(2)), last.AssertSome());
	}

	// otherwise it could never be replaced
	[Theory]
	[InlineData("x", "2026-12-20T12:00:00.0000000+00:00")]
	[InlineData("8.8.4.4", "x")]
	public async Task A_Saved_Value_That_Is_Not_Valid_Is_Ignored(string address, string at)
	{
		// Arrange
		using var db = await TestDb.CreateAsync();
		await db.ExecuteAsync(
			$"INSERT INTO setting (key, value) VALUES ('home.ipv4', '{address}'), ('home.ip.checked_at', '{at}')");

		// Act
		var last = await ReplaceAsync(db, "8.8.8.8", default);

		// Assert
		last.AssertNone();
	}

	private static async Task<Maybe<IPAddress>> ReplaceAsync(TestDb db, string address, DateTimeOffset now) =>
		(await db.WriteAsync(tx => HomeIpStore.ReplaceAsync(tx, IPAddress.Parse(address), now, TestDb.Ct))).AssertOk();
}

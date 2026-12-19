// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.Data.Tests;

public class DbTests
{
	private const string InsertSetting =
		"INSERT INTO setting (key, value) VALUES ('a', 'b')";

	private const string CountSettings =
		"SELECT count(*) FROM setting";

	[Fact]
	public async Task WriteAsync_Commits_A_Value()
	{
		using var db = await TestDb.CreateAsync();

		(await db.WriteAsync(async tx => R.Wrap(await tx.ExecuteAsync(InsertSetting, TestDb.Ct)))).AssertOk();

		Assert.Equal(1, await db.ScalarAsync(CountSettings));
	}

	[Fact]
	public async Task WriteAsync_Rolls_Back_A_Failure()
	{
		using var db = await TestDb.CreateAsync();

		var result = await db.WriteAsync<int>(async tx =>
		{
			await tx.ExecuteAsync(InsertSetting, TestDb.Ct);
			return R.Fail("named-checkzone failed");
		});

		Assert.Equal("named-checkzone failed", result.AssertFailure().Message);
		Assert.Equal(0, await db.ScalarAsync(CountSettings));
	}

	[Fact]
	public async Task WriteAsync_Rolls_Back_An_Exception_And_Returns_It()
	{
		using var db = await TestDb.CreateAsync();
		var exception = new IOException("disk full");

		var result = await db.WriteAsync<int>(async tx =>
		{
			await tx.ExecuteAsync(InsertSetting, TestDb.Ct);
			throw exception;
		});

		result.AssertFailure().AssertException(exception);
		Assert.Equal(0, await db.ScalarAsync(CountSettings));
	}

	// a publish holds its transaction open while named-checkzone runs, and the pages must still load
	[Fact]
	public async Task ReadAsync_Does_Not_Wait_For_A_Writer()
	{
		using var db = await TestDb.CreateAsync();

		var seen = await db.WriteAsync(async tx =>
		{
			await tx.ExecuteAsync(InsertSetting, TestDb.Ct);
			return R.Wrap(await db.ScalarAsync(CountSettings));
		});

		Assert.Equal(0, seen.AssertOk());
		Assert.Equal(1, await db.ScalarAsync(CountSettings));
	}

	[Fact]
	public async Task A_Database_That_Cannot_Be_Opened_Is_A_Failure()
	{
		var missing = "Data Source=" + Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "test.db");

		(await Migrator.MigrateAsync(missing, TestDb.Ct)).AssertFailure();
	}
}

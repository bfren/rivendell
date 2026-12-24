// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.Domain.Tests;

public class SerialTests
{
	private static readonly DateOnly Today = new(2026, 12, 19);

	[Fact]
	public void FirstOf_Returns_Date_With_00()
	{
		Assert.Equal(2026121900u, Serial.FirstOf(Today));
	}

	[Fact]
	public void Next_First_Change_Of_Day_Uses_Todays_First_Serial()
	{
		Assert.Equal(2026121900u, Serial.Next(2026121805u, Today));
	}

	[Fact]
	public void Next_Same_Day_Increments()
	{
		Assert.Equal(2026121902u, Serial.Next(2026121901u, Today));
	}

	[Fact]
	public void Next_After_99_Runs_Into_Next_Days_Range()
	{
		Assert.Equal(2026122000u, Serial.Next(2026121999u, Today));
	}

	[Fact]
	public void Next_Current_Ahead_Of_Today_Still_Increments()
	{
		Assert.Equal(2027010106u, Serial.Next(2027010105u, Today));
	}

	// expire is in seconds: 28 days, 30 days, then 2 days and 1 hour, of which a quarter is less than 7 days
	[Theory]
	[InlineData(2419200u, 7 * 24 * 3600, true)]
	[InlineData(2419200u, (7 * 24 * 3600) - 1, false)]
	[InlineData(2592000u, 7 * 24 * 3600, true)]
	[InlineData(172800u, 12 * 3600, true)]
	[InlineData(172800u, (12 * 3600) - 1, false)]
	[InlineData(3601u, 901, true)]
	[InlineData(3601u, 900, false)]
	[InlineData(2419200u, -60, false)] // the clock was put back
	public void IsStale_After_Seven_Days_Or_A_Quarter_Of_Expire(uint expire, int seconds, bool expected)
	{
		// Arrange
		var zone = Zones.With();
		var since = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

		// Act
		var result = Serial.IsStale(
			zone with { Soa = zone.Soa with { Expire = expire } }, since, since.AddSeconds(seconds));

		// Assert
		Assert.Equal(expected, result);
	}

	[Fact]
	public void IsStale_When_Nothing_Says_How_Old_The_Serial_Is()
	{
		Assert.True(Serial.IsStale(Zones.With(), M.None, DateTimeOffset.UnixEpoch));
	}
}

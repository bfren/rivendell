// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;

namespace Rivendell.App.Tests;

public class BackupsTests
{
	[Fact]
	public void Backups_Are_Listed_Newest_First_With_Their_Reasons_And_Commands()
	{
		// Arrange
		var deps = new BackupsDeps(() => R.Wrap<ImmutableArray<string>>(
			["2026-12-25-2300", "2026-12-26-2200-10", "2026-12-26-2200", "2026-12-26-2200-2"]),
			name => name switch
			{
				"2026-12-26-2200-10" => "manual",
				"2026-12-26-2200" => "a new one",
				_ => M.None,
			},
			default);

		// Act
		var page = GetBackups.Handle(deps).AssertOk();

		// Assert
		Assert.Equal(
			[
				new("2026-12-26 22:00", "manual", "Someone ran ./rv backup.",
					"./rv restore 2026-12-26-2200-10", "./rv delete 2026-12-26-2200-10"),
				new("2026-12-26 22:00", "", M.None,
					"./rv restore 2026-12-26-2200-2", "./rv delete 2026-12-26-2200-2"),
				new("2026-12-26 22:00", "a new one", M.None,
					"./rv restore 2026-12-26-2200", "./rv delete 2026-12-26-2200"),
				new BackupRow("2026-12-25 23:00", "", M.None,
					"./rv restore 2026-12-25-2300", "./rv delete 2026-12-25-2300"),
			],
			page.Rows);
	}

	// the name goes into a command that someone pastes into a terminal, and one with a dot isn't finished (#236)
	[Theory]
	[InlineData(".2026-12-26-2200")]
	[InlineData("2026-12-26")]
	[InlineData("2026-13-26-2200")]
	[InlineData("2026-12-26-2200-")]
	[InlineData("2026-12-26-2200-+2")]
	[InlineData("2026-12-26-2200; reboot")]
	[InlineData("mine")]
	[InlineData("")]
	public void Anything_Else_In_The_Folder_Is_Left_Out(string name)
	{
		// Arrange
		var deps = new BackupsDeps(() => R.Wrap<ImmutableArray<string>>([name]), _ => M.None, default);

		// Act
		var page = GetBackups.Handle(deps).AssertOk();

		// Assert
		Assert.Empty(page.Rows);
	}

	[Theory]
	[InlineData("28.00:00:00", "28 days")]
	[InlineData("1.00:00:00", "1 day")]
	[InlineData("1.12:00:00", "36 hours")]
	[InlineData("01:30:00", "90 minutes")]
	[InlineData("00:00:00", "0 days")]
	public void How_Long_Backups_Are_Kept_Is_In_The_Largest_Exact_Unit(string time, string expected)
	{
		// Arrange
		var deps = new BackupsDeps(
			() => R.Wrap<ImmutableArray<string>>([]),
			_ => M.None,
			TimeSpan.Parse(time, CultureInfo.InvariantCulture));

		// Act
		var page = GetBackups.Handle(deps).AssertOk();

		// Assert
		Assert.Equal(expected, page.KeepFor);
	}

	// setup.nu writes these words
	[Theory]
	[InlineData("schedule")]
	[InlineData("upgrade")]
	[InlineData("manual")]
	[InlineData("restore")]
	public void Each_Reason_Has_A_Meaning(string reason)
	{
		// Arrange
		var deps = new BackupsDeps(
			() => R.Wrap<ImmutableArray<string>>(["2026-12-26-2200"]), _ => reason, default);

		// Act
		var page = GetBackups.Handle(deps).AssertOk();

		// Assert
		Assert.NotEmpty(Assert.Single(page.Rows).Meaning.AssertSome());
	}

	[Fact]
	public void A_Folder_That_Cannot_Be_Read_Is_A_Failure()
	{
		// Arrange
		var failure = R.Fail("no permission");

		// Act
		var result = GetBackups.Handle(new(() => failure, _ => M.None, default));

		// Assert
		Assert.Equal("no permission", result.AssertFailure().Message);
	}
}

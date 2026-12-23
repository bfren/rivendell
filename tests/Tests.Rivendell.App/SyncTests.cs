// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Domain;
using static Rivendell.App.Tests.PublishFixture;

namespace Rivendell.App.Tests;

public class SyncTests
{
	[Fact]
	public async Task Nothing_Out_Of_Step_Runs_No_Tools()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		await fixture.AddAsync();

		// Act
		var log = await fixture.SyncAsync();

		// Assert
		Assert.Empty(log);
		Assert.Empty(fixture.Calls);
	}

	// named.conf includes zones.conf, so BIND can't start without one
	[Fact]
	public async Task The_First_Run_Writes_An_Empty_Configuration()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();

		// Act
		var log = await fixture.SyncAsync();

		// Assert
		Assert.Empty(log);
		Assert.Equal("", fixture.ConfText());
		Assert.Equal(["named-checkconf", "rndc reconfig"], fixture.Calls);
	}

	// a crash between putting the file in place and the commit
	[Fact]
	public async Task A_File_That_Does_Not_Match_The_Database_Is_Put_Right()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var (zoneText, confText) = (fixture.ZoneText(), fixture.ConfText());
		await File.WriteAllTextAsync(fixture.Paths.ZonePath(zone.Name), "something else", Ct);
		File.Delete(fixture.Paths.ConfPath);

		// Act
		var log = await fixture.SyncAsync();

		// Assert
		Assert.Empty(log);
		Assert.Contains("rndc reload example.com", fixture.Calls);
		await fixture.AssertUnchangedAsync(zone, zoneText, confText);
	}

	// a crash between the commit and the reload leaves the same state
	[Theory]
	[InlineData("rndc reconfig")]
	[InlineData("rndc reload")]
	public async Task A_Pending_Reload_Is_Tried_Until_It_Works(string command)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		fixture.Broken.Add(command);
		await fixture.AddAsync();

		// Act
		var failed = await fixture.SyncAsync();
		var stillPending = await fixture.PendingAsync();
		fixture.Broken.Clear();
		fixture.Calls.Clear();
		var worked = await fixture.SyncAsync();

		// Assert
		Assert.Contains("it is broken", Assert.Single(failed));
		Assert.Equal(["example.com."], stillPending);
		Assert.Empty(worked);
		Assert.Equal(["rndc reconfig", "rndc reload example.com", "rndc notify example.com"], fixture.Calls);
		Assert.Empty(await fixture.PendingAsync());
	}

	[Fact]
	public async Task A_Removed_Zone_Is_Finished_Later_If_Bind_Was_Not_There()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		fixture.Broken.Add("rndc");
		(await fixture.PublishAsync(new RemoveZone(zone.Id))).AssertOk().NotReloaded.AssertSome();
		Assert.True(File.Exists(fixture.Paths.ZonePath(zone.Name)));
		fixture.Broken.Clear();
		fixture.Calls.Clear();

		// Act
		var log = await fixture.SyncAsync();

		// Assert
		Assert.Empty(log);
		Assert.Equal(["rndc reconfig"], fixture.Calls);
		Assert.False(File.Exists(fixture.Paths.ZonePath(zone.Name)));
		Assert.Empty(await fixture.PendingAsync());
	}

	[Fact]
	public async Task One_Bad_Zone_Does_Not_Stop_The_Others()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var bad = await fixture.AddAsync();
		var good = await fixture.AddAsync("example.org");
		File.Delete(fixture.Paths.ZonePath(bad.Name));
		File.Delete(fixture.Paths.ZonePath(good.Name));
		var putZone = fixture.Deps.PutZone;
		fixture.Deps = fixture.Deps with
		{
			PutZone = (name, text, ct) =>
				name == bad.Name ? R.Fail("it is broken").AsTask<Bind.Swap>() : putZone(name, text, ct),
		};

		// Act
		var log = await fixture.SyncAsync();

		// Assert
		Assert.Single(log);
		Assert.True(File.Exists(fixture.Paths.ZonePath(good.Name)));
		Assert.Contains("rndc reload example.org", fixture.Calls);
	}

	[Fact]
	public async Task A_Database_That_Cannot_Be_Read_Is_Logged()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		await fixture.AddAsync();
		fixture.Deps = fixture.Deps with
		{
			Zones = _ => R.Fail("locked").AsTask<ImmutableArray<Zone>>(),
		};

		// Act
		var log = await fixture.SyncAsync();

		// Assert
		Assert.Single(log);
		Assert.Empty(fixture.Calls);
	}
}

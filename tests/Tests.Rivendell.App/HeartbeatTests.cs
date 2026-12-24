// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Bind;
using static Rivendell.App.Tests.PublishFixture;

namespace Rivendell.App.Tests;

/// <summary>
/// Giving a quiet zone a new serial, with a real database and files.
/// </summary>
public class HeartbeatTests
{
	private static readonly TimeSpan Week =
		TimeSpan.FromDays(7);

	[Fact]
	public async Task A_Quiet_Zone_Gets_A_New_Serial_And_Nothing_Else_Changes()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var zone = await fixture.AddAsync();
		var (zoneText, confText) = (fixture.ZoneText(), fixture.ConfText());

		// Act
		await CheckAsync(fixture, Now + Week);

		// Assert: it passed the same check as any other change, and BIND was told
		var raised = await fixture.LoadAsync(zone.Id);
		Assert.Equal(2026122600u, raised.Serial);
		Assert.Equal(zone.Records.AsEnumerable(), raised.Records);
		Assert.Equal(zoneText.Replace($"{zone.Serial}", $"{raised.Serial}"), fixture.ZoneText());
		Assert.Equal(confText, fixture.ConfText());
		Assert.Equal(["named-checkzone", "rndc reload example.com"], fixture.Calls);
		Assert.Empty(await fixture.PendingAsync());
		Assert.Equal(2, fixture.Checks); // adding the zone asked for the first status check
		Assert.Equal(
			[(raised.Serial, "heartbeat"), (zone.Serial, "import")],
			(await fixture.HistoryAsync(zone.Id)).Select(x => (x.Serial, x.Reason)));
	}

	[Fact]
	public async Task A_Zone_With_A_Newer_Serial_Is_Left_Alone()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var zone = await fixture.AddAsync();
		var quiet = await fixture.AddAsync("example.org");
		fixture.Deps = fixture.Deps with { Now = () => Now + TimeSpan.FromDays(3) };
		(await fixture.PublishAsync(SetAddress(zone, "192.0.2.2"))).AssertOk();
		fixture.Calls.Clear();

		// Act: a week after one was added, and four days after the other was changed
		await CheckAsync(fixture, Now + Week);

		// Assert
		Assert.Equal(2026122200u, (await fixture.LoadAsync(zone.Id)).Serial);
		Assert.Equal(2026122600u, (await fixture.LoadAsync(quiet.Id)).Serial);
		Assert.Equal(["named-checkzone", "rndc reload example.org"], fixture.Calls);
	}

	[Fact]
	public async Task The_Next_One_Is_A_Week_After_The_Last()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var zone = await fixture.AddAsync();

		// Act
		foreach (var days in (int[])[6, 7, 8, 13, 14, 14])
		{
			await CheckAsync(fixture, Now + TimeSpan.FromDays(days));
		}

		// Assert: on days 7 and 14
		Assert.Equal(
			[(2027010200u, "heartbeat"), (2026122600u, "heartbeat"), (2026121900u, "import")],
			(await fixture.HistoryAsync(zone.Id)).Select(x => (x.Serial, x.Reason)));
	}

	// restoring a version that changes only comments adds a version, but no serial (#136)
	[Fact]
	public async Task A_Version_With_The_Same_Serial_Does_Not_Count_As_A_New_One()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var zone = await fixture.AddAsync();
		var imported = (await fixture.HistoryAsync(zone.Id)).Single();
		fixture.Deps = fixture.Deps with { Now = () => Now + TimeSpan.FromDays(6) };
		(await HistoryPages.RestoreAsync(zone.Id, imported.Id, fixture.Editor, Ct)).AssertOk();
		var restored = await fixture.LoadAsync(zone.Id);

		// Act
		await CheckAsync(fixture, Now + Week);

		// Assert
		Assert.Equal(zone.Serial, restored.Serial);
		Assert.Equal(
			["heartbeat", "restore", "import"],
			(await fixture.HistoryAsync(zone.Id)).Select(x => x.Reason));
	}

	// whoever asked saw the zone before its turn came, and a change made meanwhile has given it a new serial
	[Fact]
	public async Task A_Zone_That_Changed_Before_Its_Turn_Is_Left_Alone()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var zone = await fixture.AddAsync();
		var edited = (await fixture.PublishAsync(SetAddress(zone, "192.0.2.2"))).AssertOk().Zones[0];
		var zoneText = fixture.ZoneText();
		fixture.Calls.Clear();

		// Act
		var result = await fixture.PublishAsync(new RaiseSerial(zone.Id, zone.Serial));

		// Assert
		Assert.Equal(edited.Serial, Assert.Single(result.AssertOk().Zones).Serial);
		Assert.Equal(edited.Serial, (await fixture.LoadAsync(zone.Id)).Serial);
		Assert.Equal(2, (await fixture.HistoryAsync(zone.Id)).Count());
		Assert.Equal(zoneText, fixture.ZoneText());
		Assert.Empty(fixture.Calls);
	}

	[Fact]
	public async Task A_Zone_That_Fails_Its_Check_Is_Not_Published_And_Does_Not_Stop_The_Others()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var broken = await fixture.AddAsync();
		var zone = await fixture.AddAsync("example.org");
		var (zoneText, confText) = (fixture.ZoneText(), fixture.ConfText());
		var run = fixture.Deps.PutZone;
		fixture.Deps = fixture.Deps with
		{
			PutZone = (name, text, ct) =>
				name == broken.Name ? R.Fail("it is broken").AsTask<Swap>() : run(name, text, ct),
		};

		// Act
		var failures = (await Heartbeat.CheckAsync(Deps(fixture, Now + Week), Ct)).AssertOk();

		// Assert
		Assert.Equal("it is broken", Assert.Single(failures).ToString());
		Assert.Equal(broken.Serial, (await fixture.LoadAsync(broken.Id)).Serial);
		Assert.Single(await fixture.HistoryAsync(broken.Id));
		Assert.Equal(zoneText, fixture.ZoneText());
		Assert.Equal(confText, fixture.ConfText());
		Assert.Equal(zone.Serial + 1, (await fixture.LoadAsync(zone.Id)).Serial);
	}

	// BIND is told again by the next sync, as after any other change
	[Fact]
	public async Task A_Zone_That_BIND_Can_Not_Reload_Stays_Pending()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var zone = await fixture.AddAsync();
		fixture.Broken.Add("rndc reload");

		// Act
		await CheckAsync(fixture, Now + Week);

		// Assert
		Assert.Equal(2026122600u, (await fixture.LoadAsync(zone.Id)).Serial);
		Assert.Equal(["example.com."], await fixture.PendingAsync());
	}

	[Fact]
	public async Task The_Checks_Go_On_After_A_Failure_Or_An_Exception()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var asked = 0;
		var log = new List<string>();
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
		var deps = Deps(fixture, Now) with
		{
			Zones = async _ =>
			{
				switch (++asked)
				{
					case 1:
						return R.Fail("it is broken");
					case 2:
						throw new InvalidOperationException("it is very broken");
					default:
						await stop.CancelAsync();
						return R.Fail("it was stopped"); // not worth logging
				}
			},
		};

		// Act
		await Heartbeat.RunAsync(deps, TimeSpan.FromMilliseconds(1), f => log.Add(f.ToString()), stop.Token)
			.WaitAsync(TimeSpan.FromSeconds(30), Ct);

		// Assert
		Assert.Equal(3, asked);
		Assert.Equal(2, log.Count);
		Assert.Equal("it is broken", log[0]);
	}

	private static HeartbeatDeps Deps(PublishFixture fixture, DateTimeOffset now) =>
		new(
			Zones: fixture.Deps.Zones,
			History: fixture.Editor.History,
			Publish: fixture.PublishAsync,
			Now: () => now);

	// the publish happens at the same time as the check that asks for it
	private static async Task CheckAsync(PublishFixture fixture, DateTimeOffset now)
	{
		fixture.Deps = fixture.Deps with { Now = () => now };
		Assert.Empty((await Heartbeat.CheckAsync(Deps(fixture, now), Ct)).AssertOk());
	}
}

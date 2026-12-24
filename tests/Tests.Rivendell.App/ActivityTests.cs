// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using Rivendell.Bind;
using Rivendell.Data;
using Rivendell.Domain;
using static Rivendell.App.Tests.PublishFixture;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.App.Tests;

public class ActivityTests
{
	private static readonly IPAddress Address =
		IPAddress.Parse("192.0.2.53");

	private static readonly Zone Example =
		With() with { Providers = [Use(Hetzner with { NsAddresses = [Address] })] };

	private static readonly Failure NoAnswer =
		R.Fail("no answer").WithKind(FailureKind.Unavailable);

	// a removed zone has no history left, so this is the only place that still says what happened to it (#181)
	[Fact]
	public async Task Every_New_Version_And_Removed_Zone_Is_Listed_Newest_First()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var removed = await fixture.AddAsync("example.org");
		(await fixture.PublishAsync(SetAddress(zone, "192.0.2.2", PublishReason.Ddns))).AssertOk();
		(await fixture.PublishAsync(new RemoveZone(removed.Id))).AssertOk();
		var deps = GetStatusTests.FakeDeps("", "") with
		{
			Zones = fixture.Deps.Zones,
			Activity = (skip, count, ct) => Db.ReadAsync(
				fixture.Database, tx => ActivityStore.LatestAsync(tx, skip, count, ct), ct),
		};

		// Act
		var page = (await GetActivity.HandleAsync(1, deps, Ct)).AssertOk();

		// Assert
		const string Time = "2026-12-19 12:00:00Z";
		Assert.Equal(
			[
				new(Time, "example.org", M.None, "Removed"),
				new(Time, "example.com", $"/zones/{zone.Id}/history", "New version with serial 2026121901 (ddns)"),
				new(Time, "example.org", M.None, "New version with serial 2026121900 (import)"),
				new ActivityRow(
					Time,
					"example.com",
					$"/zones/{zone.Id}/history",
					"New version with serial 2026121900 (import)"),
			],
			page.Rows);
	}

	[Theory]
	[InlineData(0, 1, "", "")]
	[InlineData(50, 1, "", "")]
	[InlineData(51, 1, "", "/activity?page=2")]
	[InlineData(51, 2, "/activity", "")]
	[InlineData(101, 2, "/activity", "/activity?page=3")]
	[InlineData(51, 0, "", "/activity?page=2")]
	[InlineData(51, -1, "", "/activity?page=2")]
	[InlineData(51, 9, "/activity?page=8", "")]
	[InlineData(51, int.MaxValue, "/activity?page=2147483646", "")]
	public async Task Entries_Are_In_Pages_Of_50(int count, int page, string previous, string next)
	{
		// Arrange
		var entries = Enumerable.Range(0, count).Select(x => new ActivityEntry(Now, M.None, $"{x}")).ToList();
		var deps = GetStatusTests.FakeDeps("", "") with
		{
			Activity = (skip, take, _) =>
				R.Wrap(entries.Where((_, i) => i >= skip).Take(take).ToImmutableArray()).AsTask(),
		};

		// Act
		var shown = (await GetActivity.HandleAsync(page, deps, Ct)).AssertOk();

		// Assert
		Assert.Equal((previous, next), (shown.Pager.PreviousUrl.UnwrapOr(""), shown.Pager.NextUrl.UnwrapOr("")));
		Assert.Equal(
			entries.Where((_, i) => i / 50 == Math.Max(page, 1) - 1).Select(x => x.What),
			shown.Rows.Select(x => x.What));
	}

	[Fact]
	public async Task A_Status_That_Changes_Adds_An_Entry_But_The_First_Look_Adds_None()
	{
		// Arrange
		var found = SystemFound.Nothing with { Bind = M.Wrap(R.Wrap(new BindStatus("9.20.30", Now))) };
		var seen = Seen(Example.Serial);
		var saved = new List<ActivityEntry>();
		var log = Start(() => found, () => seen, saved);

		// Act
		(await log.CheckAsync(Ct)).AssertOk();
		var first = saved.ToList();
		found = found with { Bind = M.Wrap(R.Fail<BindStatus>(NoAnswer)) };
		seen = Seen(Example.Serial - 1);
		(await log.CheckAsync(Ct)).AssertOk();
		(await log.CheckAsync(Ct)).AssertOk();

		// Assert
		Assert.Empty(first);
		Assert.Equal(
			[
				new(Now, M.None, "BIND: not working, was working"),
				new ActivityEntry(Now, Example.Name, $"Hetzner {Address}: out of date, was up to date"),
			],
			saved);
	}

	// after every new version nothing is known until the next check, which would add two entries each time
	[Fact]
	public async Task A_Status_That_Is_Not_Known_Adds_No_Entry_And_Is_Compared_With_What_It_Last_Was()
	{
		// Arrange
		var seen = M.Wrap(Seen(Example.Serial));
		var saved = new List<ActivityEntry>();
		var log = Start(() => SystemFound.Nothing, () => seen, saved);

		// Act
		(await log.CheckAsync(Ct)).AssertOk();
		seen = M.None;
		(await log.CheckAsync(Ct)).AssertOk();
		seen = Seen(Example.Serial);
		(await log.CheckAsync(Ct)).AssertOk();
		var same = saved.ToList();
		seen = M.None;
		(await log.CheckAsync(Ct)).AssertOk();
		seen = Seen(Example.Serial - 1);
		(await log.CheckAsync(Ct)).AssertOk();

		// Assert
		Assert.Empty(same);
		Assert.Equal("Hetzner 192.0.2.53: out of date, was up to date", Assert.Single(saved).What);
	}

	// a provider with no addresses has a row with only its name, which can be that of another row. Two rows with one
	// name once stopped every later look, for every zone
	[Fact]
	public async Task Of_Two_Rows_Of_A_Zone_With_The_Same_Name_The_One_That_Is_Known_Counts()
	{
		// Arrange
		var zone = Example with { Providers = [Use(Hetzner with { Name = "Registrar", NsAddresses = [] })] };
		var seen = Seen(Example.Serial) with { Registrar = R.Wrap(Hetzner.NsNames) };
		var saved = new List<ActivityEntry>();
		var log = new StatusLog(
			Deps(() => SystemFound.Nothing, () => seen) with { Zones = _ => R.Wrap<ImmutableArray<Zone>>([zone]).AsTask() },
			(entries, _) =>
			{
				saved.AddRange(entries);
				return R.True.AsTask();
			});

		// Act
		(await log.CheckAsync(Ct)).AssertOk();
		seen = seen with { Registrar = R.Wrap<ImmutableArray<DomainName>>([Name("ns.other.example")]) };
		var result = await R.TryAsync(() => log.CheckAsync(Ct));

		// Assert
		result.AssertOk();
		Assert.Equal("Registrar: different, was up to date", Assert.Single(saved).What);
	}

	[Fact]
	public async Task A_Change_That_Could_Not_Be_Saved_Is_Found_Again()
	{
		// Arrange
		var seen = Seen(Example.Serial);
		var saved = new List<ActivityEntry>();
		var broken = false;
		var log = new StatusLog(
			Deps(() => SystemFound.Nothing, () => seen),
			(entries, _) =>
			{
				if (!broken)
				{
					saved.AddRange(entries);
				}

				return (broken ? R.Fail("the disk is full") : R.True).AsTask();
			});

		// Act
		(await log.CheckAsync(Ct)).AssertOk();
		seen = Seen(Example.Serial - 1);
		broken = true;
		var failed = await log.CheckAsync(Ct);
		broken = false;
		(await log.CheckAsync(Ct)).AssertOk();

		// Assert
		failed.AssertFailure();
		Assert.Single(saved);
	}

	private static StatusLog Start(Func<SystemFound> found, Func<Maybe<Observation>> seen, List<ActivityEntry> saved) =>
		new(
			Deps(found, seen),
			(entries, _) =>
			{
				saved.AddRange(entries);
				return R.True.AsTask();
			});

	private static StatusDeps Deps(Func<SystemFound> found, Func<Maybe<Observation>> seen) =>
		GetStatusTests.FakeDeps("", "") with
		{
			Found = found,
			Zones = _ => R.Wrap<ImmutableArray<Zone>>([Example]).AsTask(),
			Seen = _ => seen(),
		};

	// home serves the zone's serial, and the nameserver the one given
	private static Observation Seen(uint theirs) =>
		new(
			Example.Serial,
			R.Wrap(M.Wrap(Example.Serial)),
			ImmutableDictionary<IPAddress, Result<Maybe<uint>>>.Empty.Add(Address, R.Wrap(M.Wrap(theirs))),
			R.Fail("not asked"),
			Now);
}

// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using Rivendell.Domain;
using Wrap.Extensions;
using static Rivendell.App.Tests.PublishFixture;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.App.Tests;

public class CheckerTests
{
	private static readonly TimeSpan Never =
		TimeSpan.FromDays(1);

	private static readonly IPAddress Address =
		IPAddress.Parse("192.0.2.53");

	private static readonly Zone Example =
		With() with { Providers = [Use(Hetzner with { NsAddresses = [Address] })] };

	[Fact]
	public async Task Every_Zone_Is_Checked_At_The_Start_And_Failed_Lookups_Are_Kept()
	{
		// Arrange
		var other = Example with { Id = 2, Name = Name("example.org") };
		var checker = new Checker(Deps(() => R.Wrap<ImmutableArray<Zone>>([Example, other])) with
		{
			HomeSerial = (zone, _) => (zone == other.Name ? R.Fail("no answer") : Serial(Example.Serial)).AsTask(),
		});

		// Act
		var log = await RunUntilAsync(checker, () => checker.Find(2) is Some<Observation>);

		// Assert
		var found = checker.Find(1).AssertSome();
		Assert.Equal((Example.Serial, Now), (found.Serial, found.At));
		Assert.Equal(Example.Serial, found.Home.AssertOk().AssertSome());
		Assert.Equal(Example.Serial, found.Nameservers[Address].AssertOk().AssertSome());
		checker.Find(2).AssertSome().Home.AssertFailure();
		checker.Find(3).AssertNone();
		Assert.Empty(log);
	}

	[Fact]
	public async Task A_Request_Is_Answered_Without_Waiting_For_The_Interval()
	{
		// Arrange
		var loads = 0;
		var checker = new Checker(Deps(() =>
		{
			loads++;
			return R.Wrap<ImmutableArray<Zone>>([Example with { Serial = (uint)loads }]);
		}));
		checker.Request();
		checker.Request(); // two changes need only one check

		// Act
		await RunUntilAsync(checker, () => checker.Find(1).IsSomeAnd(x => x.Serial == 2));

		// Assert
		Assert.Equal(2, loads);
	}

	// otherwise the second would be checked too soon, before the providers have had time to copy it
	[Fact]
	public async Task A_Change_Made_While_Another_Settles_Gets_A_Check_Of_Its_Own()
	{
		// Arrange: the second request comes once the wait for the first has begun
		var loads = 0;
		var checker = new Checker(Deps(() =>
		{
			loads++;
			return R.Wrap<ImmutableArray<Zone>>([Example]);
		}));
		checker.Request();
		var settle = TimeSpan.FromMilliseconds(500);
		var second = Task.Delay(settle / 2, Ct).ContinueWith(_ => checker.Request(), Ct);

		// Act
		await RunUntilAsync(checker, () => loads == 3, settle: settle);
		await second;

		// Assert
		Assert.Equal(3, loads);
	}

	[Fact]
	public async Task The_Checks_Go_On_After_A_Failure_Or_An_Exception()
	{
		// Arrange
		var loads = 0;
		var checker = new Checker(Deps(() => ++loads switch
		{
			1 => R.Fail("it is broken"),
			2 => throw new InvalidOperationException("it is very broken"),
			_ => R.Wrap<ImmutableArray<Zone>>([Example]),
		}));

		// Act
		var log = await RunUntilAsync(
			checker, () => checker.Find(1) is Some<Observation>, TimeSpan.FromMilliseconds(10));

		// Assert
		Assert.Equal(2, log.Count);
		Assert.Equal("it is broken", log[0]);
	}

	[Fact]
	public async Task A_Saved_Change_Asks_For_A_Check_And_A_Refused_One_Does_Not()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var before = fixture.Checks;

		// Act
		(await fixture.PublishAsync(SetAddress(zone, "192.0.2.2"))).AssertOk();
		var after = fixture.Checks;
		(await fixture.PublishAsync(new RemoveZone(zone.Id + 1))).AssertFailure();

		// Assert
		Assert.Equal(before + 1, after);
		Assert.Equal(after, fixture.Checks);
	}

	private static Result<Maybe<uint>> Serial(uint serial) =>
		R.Wrap(M.Wrap(serial));

	private static CheckDeps Deps(Func<Result<ImmutableArray<Zone>>> zones) =>
		new(
			Zones: async _ => zones(),
			HomeSerial: (_, _) => Serial(Example.Serial).AsTask(),
			Serial: (_, _, _) => Serial(Example.Serial).AsTask(),
			Delegation: (_, _) => R.Wrap(ImmutableArray<DomainName>.Empty).AsTask(),
			Now: () => Now);

	// run until something is true, then stop cleanly
	private static async Task<List<string>> RunUntilAsync(
		Checker checker,
		Func<bool> done,
		TimeSpan? interval = null,
		TimeSpan? settle = null)
	{
		var log = new List<string>();
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
		var running = checker.RunAsync(
			interval ?? Never, settle ?? TimeSpan.Zero, f => log.Add(f.ToString()), stop.Token);
		for (var i = 0; i < 1000 && !done(); i++)
		{
			await Task.Delay(10, Ct);
		}

		Assert.True(done());
		await stop.CancelAsync();
		await running.WaitAsync(TimeSpan.FromSeconds(30), Ct);
		return log;
	}
}

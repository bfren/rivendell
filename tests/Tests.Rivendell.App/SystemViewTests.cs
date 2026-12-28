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

public class SystemViewTests
{
	private const string Endpoints =
		"key=\t8.8.8.8:51820\n";

	private static readonly IPAddress Address =
		IPAddress.Parse("192.0.2.53");

	private static readonly Failure NoAnswer =
		R.Fail("no answer").WithKind(FailureKind.Unavailable);

	private static readonly HomeSeen Seen =
		new(IPAddress.Parse("8.8.8.8"), Now.AddMinutes(-2));

	private static readonly Zone Example =
		With() with { Providers = [Use(Hetzner with { NsAddresses = [Address] })] };

	private static readonly IPAddress First =
		IPAddress.Parse("192.0.2.1");

	private static readonly IPAddress Second =
		IPAddress.Parse("192.0.2.2");

	private static readonly IPAddress Notified =
		IPAddress.Parse("192.0.2.3");

	private static readonly IPAddress Unused =
		IPAddress.Parse("192.0.2.4");

	// the relay has no IPv6, so that address is never asked for
	private static readonly Provider One =
		Hetzner with
		{
			Id = 101,
			Name = "One",
			TransferIps = [First, IPAddress.Parse("2001:db8::1")],
			NotifyIps = [Notified],
		};

	private static readonly Provider Two =
		Hetzner with { Id = 102, Name = "Two", TransferIps = [Second], NotifyIps = [Notified] };

	[Fact]
	public void Nothing_Is_Known_Before_The_First_Check()
	{
		// Act
		StatusRow[] rows =
		[
			SystemView.Tunnel(SystemFound.Nothing, Home(M.None)),
			SystemView.HomeAddress(SystemFound.Nothing, Home(M.None), Now),
			SystemView.Remote(SystemFound.Nothing, "0.5.0"),
			SystemView.Bind(SystemFound.Nothing),
			SystemView.LetIn(SystemFound.Nothing, R.Wrap(ImmutableArray<Zone>.Empty)),
			Zones([], []),
		];

		// Assert
		Assert.All(rows, x => Assert.Equal("?", x.Pill.Text));
	}

	[Fact]
	public void A_Tunnel_That_Is_Down_Says_Why_And_When_It_Was_Last_Up()
	{
		// Arrange
		var up = Asked(Endpoints);
		var down = Asked(NoAnswer) with { LastAnswered = Now.AddHours(-1) };

		// Act
		var working = SystemView.Tunnel(up, Home(Seen));
		var broken = SystemView.Tunnel(down, Home(Seen));

		// Assert
		Assert.Equal(("✓", "working"), (working.Pill.Text, working.Pill.Meaning));
		Assert.Equal(("✗", "not working", "bg-red-lt"), (broken.Pill.Text, broken.Pill.Meaning, broken.Pill.Css));
		Assert.Equal(
			[
				"The remote did not answer at 2026-12-19 12:00:00Z.",
				"It last answered at 2026-12-19 11:00:00Z.",
				"no answer",
			],
			broken.Details);
	}

	// what the app remembers is lost when it restarts, but the time of home's address is saved
	[Fact]
	public void After_A_Restart_The_Tunnel_Was_Last_Up_When_The_Address_Was_Seen() =>
		Assert.Contains(
			"It last answered at 2026-12-19 11:58:00Z.",
			SystemView.Tunnel(Asked(NoAnswer), Home(Seen)).Details);

	[Fact]
	public void An_Error_From_The_Remote_Does_Not_Mean_That_The_Tunnel_Is_Down() =>
		Assert.Equal(
			"!",
			SystemView.Tunnel(Asked(R.Fail("500").WithKind(FailureKind.Unexpected)), Home(M.None)).Pill.Text);

	[Theory]
	[InlineData(Endpoints, 2, "✓")]
	[InlineData(Endpoints, 6, "!")]
	[InlineData("key=\t10.0.0.1:51820\n", 2, "!")] // not public
	public void Homes_Address_Is_Amber_When_It_Is_Old_Or_Not_Public(string endpoints, int minutes, string mark)
	{
		// Act
		var row = SystemView.HomeAddress(Asked(endpoints), Home(Seen with { At = Now.AddMinutes(-minutes) }), Now);

		// Assert
		Assert.Equal(mark, row.Pill.Text);
		Assert.Equal("8.8.8.8", row.Details[0]);
		Assert.Equal(endpoints != Endpoints, row.Details.Any(x => x.Contains("10.0.0.1, which is not a public address")));
	}

	[Fact]
	public void An_Address_That_Can_Not_Be_Read_Is_Described() =>
		Assert.Equal(["it is broken"], SystemView.HomeAddress(Asked(Endpoints), R.Fail("it is broken"), Now).Details);

	// amber, because it is normal partway through an upgrade
	[Fact]
	public void Only_The_Same_Version_Is_Green_And_None_Is_Red()
	{
		// Arrange
		Result<Maybe<string>>[] versions =
			[R.Wrap(M.Wrap("0.5.0")), R.Wrap(M.Wrap("0.4.1")), R.Wrap<Maybe<string>>(M.None), NoAnswer];

		// Act
		var rows = versions
			.Select(x => SystemView.Remote(SystemFound.Nothing with { RemoteVersion = M.Wrap(x) }, "0.5.0"))
			.ToArray();

		// Assert
		Assert.Equal(["✓", "!", "!", "?"], rows.Select(x => x.Pill.Text));
		Assert.Equal(["0.4.1", "Home has 0.5.0. This is normal partway through an upgrade."], rows[1].Details);
		Assert.Contains("Too old to say", rows[2].Details[0]);
	}

	[Fact]
	public void Bind_Is_Red_Only_When_It_Can_Not_Be_Reached()
	{
		// Arrange
		Result<BindStatus>[] found = [new BindStatus("9.20.30", Now), NoAnswer, R.Fail("Could not run rndc")];

		// Act
		var rows = found.Select(x => SystemView.Bind(SystemFound.Nothing with { Bind = M.Wrap(x) })).ToArray();

		// Assert
		Assert.Equal(["✓", "✗", "?"], rows.Select(x => x.Pill.Text));
		Assert.Equal(["Running version 9.20.30.", "Started at 2026-12-19 12:00:00Z."], rows[0].Details);
		Assert.Equal(["Could not run rndc"], rows[2].Details);
	}

	[Fact]
	public void Only_The_Addresses_That_Zones_Need_Being_Let_In_Leaves_Nothing_To_Do()
	{
		// Act
		var row = LetIn([First, Second, Notified], Uses(One), Uses(One, Two));

		// Assert
		Assert.Equal("✓", row.Pill.Text);
		Assert.Empty(row.Steps);
	}

	// one command, because each run starts the relay again. The address that isn't needed can wait
	[Fact]
	public void A_Provider_That_Is_Blocked_Is_Named_With_The_Command_That_Lets_It_In()
	{
		// Act
		var row = LetIn([First, Unused], Uses(One), Uses(Two));

		// Assert
		Assert.Equal(("!", "needs attention"), (row.Pill.Text, row.Pill.Meaning));
		Assert.Equal(
			[
				"The relay doesn't let in One from 192.0.2.3.",
				"The relay doesn't let in Two from 192.0.2.2, 192.0.2.3.",
			],
			row.Details);
		Assert.Equal(["./rv provider 192.0.2.3,192.0.2.2"], Values(row));
	}

	[Fact]
	public void An_Address_That_No_Zone_Needs_Is_Only_A_Tidy_Up()
	{
		// Act
		var row = LetIn([Unused, Notified, First], Uses(One));

		// Assert
		Assert.Equal("✓", row.Pill.Text);
		Assert.Equal(["SECONDARIES=192.0.2.1,192.0.2.3", "docker compose up -d --wait"], Values(row));
	}

	// an empty line would stop the relay from starting
	[Fact]
	public void No_Line_Is_Suggested_If_No_Address_Is_Needed()
	{
		// Act
		var rows = new[] { LetIn([First]), LetIn([First], Uses()) };

		// Assert
		Assert.All(rows, x => Assert.Equal("✓", x.Pill.Text));
		Assert.All(rows, x => Assert.Empty(x.Steps));
	}

	[Fact]
	public void Which_Addresses_Are_Let_In_Is_Not_Known_If_The_Remote_Or_The_Zones_Can_Not_Say()
	{
		// Arrange
		Result<Maybe<ImmutableArray<IPAddress>>> tooOld = R.Wrap<Maybe<ImmutableArray<IPAddress>>>(M.None);
		var zones = R.Wrap(ImmutableArray.Create(Uses(One)));

		// Act
		StatusRow[] rows =
		[
			SystemView.LetIn(SystemFound.Nothing with { Secondaries = M.Wrap(tooOld) }, zones),
			SystemView.LetIn(
				SystemFound.Nothing with { Secondaries = R.Fail<Maybe<ImmutableArray<IPAddress>>>("no answer") },
				zones),
			SystemView.LetIn(Lets([First]), R.Fail("no zones")),
		];

		// Assert
		Assert.All(rows, x => Assert.Equal("?", x.Pill.Text));
		Assert.Contains("too old", rows[0].Details[0]);
		Assert.Equal(["no answer"], rows[1].Details);
		Assert.Equal(["no zones"], rows[2].Details);
	}

	[Fact]
	public void Zones_Are_Counted_And_Those_That_Need_Looking_At_Are_Named()
	{
		// Arrange: each has an ID that says what the check found
		var zones = ImmutableArray.Create(
			Example with { Id = 1 },
			Example with { Id = 2, Name = Name("behind.example") },
			Example with { Id = 3, Name = Name("missing.example") },
			Example with { Id = 4, Name = Name("new.example") },
			Example with { Id = 5, Name = Name("newer.example") });

		// Act: a zone that has been removed has no page to link to
		var row = Zones(zones, [Name("behind.example"), Name("gone.example")]);

		// Assert
		Assert.Equal(("✗", "not served"), (row.Pill.Text, row.Pill.Meaning));
		Assert.Equal(
			[
				"1 up to date",
				"1 out of date: behind.example=/zones/2",
				"1 not served: missing.example=/zones/3",
				"2 not known: new.example=/zones/4, newer.example=/zones/5",
				"BIND has not been told yet: behind.example=/zones/2, gone.example=none",
			],
			row.Zones.Select(x => x.Text + string.Concat(
				x.Named.Select(y => $"{y.Separator}{y.Name}={y.Url.UnwrapOr("none")}"))));
		Assert.Empty(row.Details);
	}

	// the registrar differs in all of these, which is normal for as long as a migration takes
	[Fact]
	public void Zones_Are_Green_Until_Bind_Has_Not_Been_Told_About_One()
	{
		// Act
		var green = Zones([Example], []);
		var pending = Zones([Example], [Example.Name]);

		// Assert
		Assert.Equal("✓", green.Pill.Text);
		Assert.Equal("!", pending.Pill.Text);
	}

	[Fact]
	public void Zones_That_Can_Not_Be_Read_Are_Described()
	{
		// Act
		var row = SystemView.Zones(R.Fail("no zones"), R.Fail("no list"), Check);

		// Assert
		Assert.Equal("?", row.Pill.Text);
		Assert.Equal(["no zones", "no list"], row.Details);
	}

	[Theory]
	[InlineData(0, "less than a minute ago")]
	[InlineData(1, "1 minute ago")]
	[InlineData(150, "2 hours ago")]
	[InlineData(4320, "3 days ago")]
	public void Rivendell_Says_How_Long_It_Has_Been_Running(int minutes, string expected) =>
		Assert.EndsWith(
			$", {expected}.",
			SystemView.Rivendell("0.5.0", Now.AddMinutes(-minutes), Now).Details[1]);

	private static StatusRow LetIn(ImmutableArray<IPAddress> addresses, params ImmutableArray<Zone> zones) =>
		SystemView.LetIn(Lets(addresses), zones);

	private static SystemFound Lets(ImmutableArray<IPAddress> addresses) =>
		SystemFound.Nothing with { Secondaries = R.Wrap(M.Wrap(addresses)) };

	private static Zone Uses(params Provider[] providers) =>
		With() with { Providers = [.. providers.Select(x => Use(x))] };

	private static IEnumerable<string> Values(StatusRow row) =>
		row.Steps.SelectMany(x => x.Values).Select(x => x.Value);

	private static StatusRow Zones(ImmutableArray<Zone> zones, ImmutableArray<DomainName> pending) =>
		SystemView.Zones(zones, pending, Check);

	private static Maybe<Observation> Check(long id) =>
		id switch
		{
			1 => Found(M.Wrap(Example.Serial)),
			2 => Found(M.Wrap(Example.Serial - 1)),
			3 => Found(M.None),
			_ => M.None,
		};

	private static Observation Found(Maybe<uint> served) =>
		new(
			Example.Serial,
			R.Wrap(M.Wrap(Example.Serial)),
			ImmutableDictionary<IPAddress, Result<Maybe<uint>>>.Empty.Add(Address, R.Wrap(served)),
			ImmutableArray.Create(Name("ns.old.example")),
			Now);

	private static SystemFound Asked(Result<string> endpoints) =>
		SystemFound.Nothing with { Relay = new RelayAnswer(endpoints, Now) };

	private static Result<Maybe<HomeSeen>> Home(Maybe<HomeSeen> seen) =>
		R.Wrap(seen);
}

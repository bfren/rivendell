// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using Rivendell.Domain;
using static Rivendell.App.Tests.PublishFixture;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.App.Tests;

public class StatusViewTests
{
	private static readonly IPAddress First =
		IPAddress.Parse("192.0.2.1");

	private static readonly IPAddress Second =
		IPAddress.Parse("2001:db8::2");

	private static readonly Zone Example =
		With() with { Providers = [Use(Hetzner with { NsAddresses = [First, Second] }), Use(FreeDns)] };

	private static readonly Observation UpToDate = new(
		Example.Serial,
		Serial(Example.Serial),
		ImmutableDictionary<IPAddress, Result<Maybe<uint>>>.Empty
			.Add(First, Serial(Example.Serial))
			.Add(Second, Serial(Example.Serial)),
		ZoneFile.Nameservers(Example),
		Now);

	[Fact]
	public void Each_Place_Has_A_Mark()
	{
		// Act
		var pills = StatusView.Pills(Example, UpToDate);

		// Assert: no addresses have been added for 1984
		Assert.Equal(["Home ✓", "Registrar ✓", "Hetzner 2/2 ✓", "1984 ?"], pills.Select(x => x.Text));
	}

	[Fact]
	public void Nothing_Is_Known_Before_The_First_Check()
	{
		// Act
		var pills = StatusView.Pills(Example, M.None);
		var card = StatusView.Card(Example, M.None);

		// Assert
		Assert.Equal(["Home ?", "Registrar ?", "Hetzner 0/2 ?", "1984 ?"], pills.Select(x => x.Text));
		Assert.Equal("Not checked yet", card.Checked);
	}

	// otherwise every provider would look up to date, with a change that none of them has
	[Fact]
	public void Serials_From_Before_The_Last_Change_Are_Not_Used()
	{
		// Act
		var pills = StatusView.Pills(Example with { Serial = Example.Serial + 1 }, UpToDate);

		// Assert
		Assert.Equal(["Home ?", "Registrar ✓", "Hetzner 0/2 ?", "1984 ?"], pills.Select(x => x.Text));
	}

	[Fact]
	public void The_Details_Say_What_Each_Server_Serves()
	{
		// Arrange
		var seen = UpToDate with
		{
			Nameservers = UpToDate.Nameservers
				.SetItem(First, Serial(5))
				.SetItem(Second, R.Fail("It did not answer")),
		};

		// Act
		var rows = StatusView.Card(Example, seen).Rows;

		// Assert
		Assert.Equal(
			[
				"Home ✓ Serves serial 2026121901.",
				"Registrar ✓ Lists the same nameservers as Rivendell.",
				"Hetzner 192.0.2.1 ! Serves serial 5.",
				"Hetzner 2001:db8::2 ? It did not answer",
				"1984 ? No nameserver addresses have been added to this provider.",
			],
			rows.Select(x => $"{x.Name} {x.Pill.Text} {string.Join(' ', x.Details)}"));
	}

	// an old version still answers visitors, but a nameserver without the zone doesn't (#134)
	[Fact]
	public void Not_Serving_The_Zone_Is_Worse_Than_Serving_An_Old_Version()
	{
		// Arrange
		var behind = UpToDate with { Nameservers = UpToDate.Nameservers.SetItem(First, Serial(5)) };
		var missing = behind with { Nameservers = behind.Nameservers.SetItem(Second, R.Wrap<Maybe<uint>>(M.None)) };

		// Act
		var old = StatusView.Pills(Example, behind)[2];
		var none = StatusView.Pills(Example, missing)[2];
		var row = StatusView.Card(Example, missing).Rows[3];

		// Assert
		Assert.Equal(new("Hetzner 1/2 !", "not all up to date", "bg-yellow-lt") { ZonesUrl = "/?provider=1" }, old);
		Assert.Equal(new("Hetzner 0/2 ✗", "not served", "bg-red-lt") { ZonesUrl = "/?provider=1" }, none);
		Assert.Equal(new("✗", "not served", "bg-red-lt"), row.Pill);
		Assert.Equal(["Answers, but does not serve this zone."], row.Details);
	}

	// red would look the same as a provider where nobody can reach the zone (#207)
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void A_Provider_Is_Amber_If_Only_Some_Of_Its_Nameservers_Are_Right(bool answers)
	{
		// Arrange
		var seen = UpToDate with
		{
			Nameservers = UpToDate.Nameservers.SetItem(
				Second, answers ? R.Wrap<Maybe<uint>>(M.None) : R.Fail("It did not answer")),
		};

		// Act
		var pills = StatusView.Pills(Example, seen);

		// Assert
		Assert.Contains(new("Hetzner 1/2 !", "not all up to date", "bg-yellow-lt") { ZonesUrl = "/?provider=1" }, pills);
	}

	[Fact]
	public void A_Registrar_That_Differs_Says_What_To_Change_There()
	{
		// Arrange
		var seen = UpToDate with
		{
			Registrar = ImmutableArray.Create(Name("ns1.first-ns.de"), Name("ns.old.example")),
		};

		// Act
		var row = StatusView.Card(Example, seen).Rows[1];

		// Assert
		Assert.Equal(new("!", "different", "bg-yellow-lt"), row.Pill);
		Assert.Equal(
			[
				"To add at the registrar: robotns2.second-ns.de, ns0.1984.is",
				"To remove at the registrar: ns.old.example",
			],
			row.Details.Skip(1));
	}

	[Fact]
	public void A_Registrar_That_Could_Not_Be_Checked_Is_Not_Shown_As_Different()
	{
		// Act
		var row = StatusView.Card(Example, UpToDate with { Registrar = R.Fail("It did not answer") }).Rows[1];

		// Assert
		Assert.Equal("?", row.Pill.Text);
		Assert.Equal(["It did not answer"], row.Details);
	}

	// the page closes the table only if there is nothing in it to look at (#73)
	[Theory]
	[InlineData("same", true)]
	[InlineData("one is behind", false)]
	[InlineData("one did not answer", false)]
	[InlineData("the registrar differs", false)]
	[InlineData("changed since", false)]
	[InlineData("not checked", false)]
	public void It_Is_Up_To_Date_Only_If_Every_Row_Is_Green(string found, bool expected)
	{
		// Arrange
		var zone = Example with { Providers = [Example.Providers[0]] };
		var same = UpToDate with { Registrar = ZoneFile.Nameservers(zone) };
		Maybe<Observation> seen = found switch
		{
			"one is behind" => same with { Nameservers = same.Nameservers.SetItem(Second, Serial(5)) },
			"one did not answer" => same with { Nameservers = same.Nameservers.SetItem(Second, R.Fail("no")) },
			"the registrar differs" => same with { Registrar = ImmutableArray.Create(Name("ns.old.example")) },
			"changed since" => same with { Serial = zone.Serial - 1 },
			"not checked" => M.None,
			_ => same,
		};

		// Act
		var card = StatusView.Card(zone, seen);

		// Assert
		Assert.Equal(expected, card.UpToDate);
	}

	private static Result<Maybe<uint>> Serial(uint serial) =>
		R.Wrap(M.Wrap(serial));
}

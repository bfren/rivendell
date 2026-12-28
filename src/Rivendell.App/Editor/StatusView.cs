// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// A mark, with or without a name.
/// </summary>
/// <param name="Text">What to show, such as <c>Home ✓</c>.</param>
/// <param name="Meaning">What the mark means, for those who can't see it or don't know it.</param>
/// <param name="Css">The classes that colour it.</param>
public sealed record StatusPill(string Text, string Meaning, string Css)
{
	/// <summary>
	/// Gets the list of zones that use the provider that the mark is about, if it links there.
	/// </summary>
	public Maybe<string> ZonesUrl { get; init; }
}

/// <summary>
/// What a check found about one server, the registrar or another part of the system.
/// </summary>
/// <param name="Name">What was checked.</param>
/// <param name="Pill">The mark.</param>
/// <param name="Details">What it found, with a line for each part.</param>
public sealed record StatusRow(string Name, StatusPill Pill, ImmutableArray<string> Details)
{
	/// <summary>
	/// Gets the lines that name zones, which come before the others.
	/// </summary>
	public ImmutableArray<ZonesLine> Zones { get; init; } =
		[];

	/// <summary>
	/// Gets what to do about it, which comes after the other lines.
	/// </summary>
	public ImmutableArray<SetupStep> Steps { get; init; } =
		[];
}

/// <summary>
/// A line that names zones.
/// </summary>
/// <param name="Text">What it says about them, with a space after it if any are named.</param>
/// <param name="Named">The zones.</param>
public sealed record ZonesLine(string Text, ImmutableArray<NamedZone> Named);

/// <summary>
/// A zone that a line names.
/// </summary>
/// <param name="Separator">What to show between it and the one before, or nothing if it is the first.</param>
/// <param name="Name">The name, without its trailing dot.</param>
/// <param name="Url">The zone's page, or <c>None</c> if it has been removed.</param>
public sealed record NamedZone(string Separator, string Name, Maybe<string> Url);

/// <summary>
/// View model for the status of a zone.
/// </summary>
/// <param name="Checked">When it was last checked.</param>
/// <param name="UpToDate">Whether every row is green.</param>
/// <param name="Rows">Home BIND, then the registrar, then each provider's nameservers.</param>
public sealed record StatusCard(string Checked, bool UpToDate, ImmutableArray<StatusRow> Rows);

/// <summary>
/// Turns what a status check found into what the pages show.
/// </summary>
public static class StatusView
{
	private const string NotChecked =
		"Not checked since the last change.";

	/// <summary>
	/// Return one mark each for home BIND, the registrar and every provider. A provider's links to its zones.
	/// </summary>
	/// <param name="zone">The zone as it is now.</param>
	/// <param name="seen">What the last check found.</param>
	/// <returns>The marks, in that order.</returns>
	internal static ImmutableArray<StatusPill> Pills(Zone zone, Maybe<Observation> seen)
	{
		var serials = Serials(zone, seen);
		return
		[
			Pill("Home ", Home(zone, serials).Mark),
			RegistrarPill("Registrar ", Registrar(zone, seen).Mark),
			.. zone.Providers.Select(x => ProviderPill(x.Provider, serials) with
			{
				ZonesUrl = Links.ZonesAt(x.Provider.Id),
			}),
		];
	}

	/// <summary>
	/// Return everything the last check found.
	/// </summary>
	/// <param name="zone">The zone as it is now.</param>
	/// <param name="seen">What the last check found.</param>
	/// <returns>The view model.</returns>
	internal static StatusCard Card(Zone zone, Maybe<Observation> seen)
	{
		var serials = Serials(zone, seen);
		var registrar = Registrar(zone, seen);
		ImmutableArray<StatusRow> rows =
		[
			Row("Home", Home(zone, serials)),
			new("Registrar", RegistrarPill("", registrar.Mark), registrar.Details),
			.. zone.Providers.SelectMany(x => Nameservers(x.Provider, serials)),
		];
		return new(
			CheckedAt(seen.Map(x => x.At)),
			rows.All(x => x.Pill == Pill("", Mark.Same)),
			rows);
	}

	/// <summary>
	/// Return whether every nameserver of a provider is green.
	/// </summary>
	/// <param name="zone">The zone as it is now.</param>
	/// <param name="provider">The provider.</param>
	/// <param name="seen">What the last check found.</param>
	/// <returns>
	/// Whether they all are, which is <see langword="false"/> if there are none or the zone has changed since the check.
	/// </returns>
	internal static bool IsUpToDate(Zone zone, Provider provider, Maybe<Observation> seen) =>
		ZoneStatus.All(Marks(provider, Serials(zone, seen))) == Mark.Same;

	/// <summary>
	/// Return the mark of one nameserver.
	/// </summary>
	/// <param name="zone">The zone as it is now.</param>
	/// <param name="address">The nameserver's address.</param>
	/// <param name="seen">What the last check found.</param>
	/// <returns>The mark, which is unknown if it didn't answer or the zone has changed since the check.</returns>
	internal static Mark Nameserver(Zone zone, IPAddress address, Maybe<Observation> seen) =>
		Nameserver(address, Serials(zone, seen)).Mark;

	/// <summary>
	/// Return the worst mark of home BIND and every provider, without the registrar.
	/// </summary>
	/// <param name="zone">The zone as it is now.</param>
	/// <param name="seen">What the last check found.</param>
	/// <returns>The mark, which is unknown if a provider has no nameserver addresses.</returns>
	internal static Mark Servers(Zone zone, Maybe<Observation> seen)
	{
		var serials = Serials(zone, seen);
		return ZoneStatus.All(
			[Home(zone, serials).Mark, .. zone.Providers.Select(x => ZoneStatus.All(Marks(x.Provider, serials)))]);
	}

	/// <summary>
	/// Return when something was last checked, for people to read.
	/// </summary>
	/// <param name="at">The time, or <c>None</c> if it has not been checked.</param>
	/// <returns>The text.</returns>
	internal static string CheckedAt(Maybe<DateTimeOffset> at) =>
		at.Match(
			fNone: () => "Not checked yet",
			fSome: x => "Checked " + x.ToString("u", F.DisplayCulture));

	/// <summary>
	/// Return a mark, in its colour. Each has its own symbol, for those who can't tell the colours apart.
	/// </summary>
	/// <param name="label">What to show before the symbol, with a space after it, or nothing.</param>
	/// <param name="mark">The mark.</param>
	/// <returns>What to show, with what the mark means for a zone.</returns>
	internal static StatusPill Pill(string label, Mark mark) =>
		mark switch
		{
			Mark.Same => new(label + "✓", "up to date", "bg-green-lt"),
			Mark.Different => new(label + "!", "out of date", "bg-yellow-lt"),
			Mark.NotServed => new(label + "✗", "not served", "bg-red-lt"),
			_ => new(label + "?", "not known", "bg-secondary-lt"),
		};

	// the serials say nothing about a change made after they were looked up
	private static Maybe<Observation> Serials(Zone zone, Maybe<Observation> seen) =>
		seen.Filter(x => x.Serial == zone.Serial);

	private static (Mark Mark, ImmutableArray<string> Details) Home(Zone zone, Maybe<Observation> serials) =>
		serials.Match(
			fNone: () => (Mark.Unknown, [NotChecked]),
			fSome: x => (ZoneStatus.Home(x.Home, zone.Serial), ImmutableArray.Create(Describe(x.Home))));

	private static (Mark Mark, ImmutableArray<string> Details) Nameserver(
		IPAddress address,
		Maybe<Observation> serials) =>
		serials
			.Bind(x => x.Nameservers.GetValueOrNone(address).Map(found => (Found: found, x.Home)))
			.Match(
				fNone: () => (Mark.Unknown, [NotChecked]),
				fSome: x => (ZoneStatus.Nameserver(x.Found, x.Home), ImmutableArray.Create(Describe(x.Found))));

	private static IEnumerable<StatusRow> Nameservers(Provider provider, Maybe<Observation> serials) =>
		provider.NsAddresses.IsEmpty
			? [Row(provider.Name, (Mark.Unknown, ["No nameserver addresses have been added to this provider."]))]
			: provider.NsAddresses.Select(x => Row($"{provider.Name} {x}", Nameserver(x, serials)));

	private static (Mark Mark, ImmutableArray<string> Details) Registrar(Zone zone, Maybe<Observation> seen) =>
		seen.Match(
			fNone: () => (Mark.Unknown, ["Not checked yet."]),
			fSome: x => x.Registrar.Match(
				fFail: f => (Mark.Unknown, [f.ToString()]),
				fOk: listed => Registrar(zone, listed)));

	private static (Mark Mark, ImmutableArray<string> Details) Registrar(Zone zone, ImmutableArray<DomainName> listed)
	{
		var (add, remove) = ZoneStatus.Registrar(zone, listed);
		return add.IsEmpty && remove.IsEmpty
			? (Mark.Same, ["Lists the same nameservers as Rivendell."])
			: (
				Mark.Different,
				[
					"Lists different nameservers from Rivendell, which is normal partway through a migration.",
					.. Names("To add at the registrar: ", add),
					.. Names("To remove at the registrar: ", remove),
				]);
	}

	private static ImmutableArray<string> Names(string label, ImmutableArray<DomainName> names) =>
		names.IsEmpty ? [] : [label + string.Join(", ", names.Select(ZonePages.Display))];

	private static string Describe(Result<Maybe<uint>> serial) =>
		serial switch
		{
			Ok<Maybe<uint>>(Some<uint>(var x)) => $"Serves serial {Form.Text(x)}.",
			Ok<Maybe<uint>>(None) => "Answers, but does not serve this zone.",
			Failure f => f.ToString(),
		};

	private static ImmutableArray<Mark> Marks(Provider provider, Maybe<Observation> serials) =>
		[.. provider.NsAddresses.Select(x => Nameserver(x, serials).Mark)];

	private static StatusPill ProviderPill(Provider provider, Maybe<Observation> serials)
	{
		var marks = Marks(provider, serials);
		var same = marks.Count(x => x == Mark.Same);
		var count = marks.IsEmpty ? "" : string.Create(CultureInfo.InvariantCulture, $"{same}/{marks.Length} ");
		var label = $"{provider.Name} {count}";

		// red is for when none is right, because the zone still works there if one is (#207)
		return same > 0 && same < marks.Length
			? Pill(label, Mark.Different) with { Meaning = "not all up to date" }
			: Pill(label, ZoneStatus.All(marks));
	}

	private static StatusRow Row(string name, (Mark Mark, ImmutableArray<string> Details) found) =>
		new(name, Pill("", found.Mark), found.Details);

	// it has no serial to be out of date, and differs for as long as a migration takes (#134)
	private static StatusPill RegistrarPill(string label, Mark mark) =>
		mark == Mark.Different
			? Pill(label, mark) with { Meaning = "different" }
			: Pill(label, mark);
}

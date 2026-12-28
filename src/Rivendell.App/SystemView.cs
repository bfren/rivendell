// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using Rivendell.Data;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// Turns what is known about each part of the system into a row of the status page.
/// </summary>
internal static class SystemView
{
	/// <summary>
	/// How old home's address can be before its row says so. It is asked for every minute, so this lets a few go
	/// unanswered.
	/// </summary>
	internal static readonly TimeSpan HomeIsStale =
		TimeSpan.FromMinutes(5);

	/// <summary>
	/// Return whether the remote answers through the tunnel.
	/// </summary>
	/// <param name="found">What was last found.</param>
	/// <param name="home">
	/// The last home address that was seen, whose time says when the remote last answered before the app started.
	/// </param>
	/// <returns>The row.</returns>
	internal static StatusRow Tunnel(SystemFound found, Result<Maybe<HomeSeen>> home) =>
		found.Relay is Some<RelayAnswer>(var last)
			? last.Endpoints.Match(
				fOk: _ => Row("Tunnel", Mark.Same, $"The remote answered at {Time(last.At)}."),
				fFail: f => SystemChecker.HasAnswered<string>(f)
					? Row("Tunnel", Mark.Different, $"The remote answered at {Time(last.At)}, but with an error.", f.ToString())
					: Row(
						"Tunnel",
						Mark.NotServed,
						[$"The remote did not answer at {Time(last.At)}.", .. LastAnswered(found, home), f.ToString()]))
			: Row("Tunnel", Mark.Unknown, ["Not checked yet.", .. LastAnswered(found, home)]);

	/// <summary>
	/// Return home's address, and whether it is recent.
	/// </summary>
	/// <param name="found">What was last found, which may say why there is no address.</param>
	/// <param name="home">The last address that was seen.</param>
	/// <param name="now">The time.</param>
	/// <returns>The row.</returns>
	internal static StatusRow HomeAddress(SystemFound found, Result<Maybe<HomeSeen>> home, DateTimeOffset now)
	{
		const string name = "Home's address";

		// the tunnel's row says why there was no answer, so this says only what was wrong with an answer
		var problem = found.Relay
			.Bind(x => x.Endpoints is Ok<string>(var endpoints) && HomeIp.Read(endpoints) is Failure f
				? M.Wrap(f.ToString())
				: M.None);
		ImmutableArray<string> why = problem is Some<string>(var text) ? [text] : [];

		return home switch
		{
			Ok<Maybe<HomeSeen>>(Some<HomeSeen>(var seen)) => Row(
				name,
				why.IsEmpty && now - seen.At < HomeIsStale ? Mark.Same : Mark.Different,
				[seen.Address.ToString(), $"Last seen at {Time(seen.At)}.", .. why]),
			Ok<Maybe<HomeSeen>>(None) =>
				Row(name, why.IsEmpty ? Mark.Unknown : Mark.Different, ["Not seen yet.", .. why]),
			Failure f => Row(name, Mark.Unknown, f.ToString()),
		};
	}

	/// <summary>
	/// Return the remote's version, and whether it is the same as this one.
	/// </summary>
	/// <param name="found">What was last found.</param>
	/// <param name="version">The version of this app.</param>
	/// <returns>The row, which is never red: a different version is normal partway through an upgrade.</returns>
	internal static StatusRow Remote(SystemFound found, string version)
	{
		const string name = "Remote's version";
		return found.RemoteVersion.Match(
			fNone: () => Row(name, Mark.Unknown, "Not checked yet."),
			fSome: x => x switch
			{
				Ok<Maybe<string>>(Some<string>(var theirs)) => theirs == version
					? Row(name, Mark.Same, theirs)
					: Row(name, Mark.Different, theirs, $"Home has {version}. This is normal partway through an upgrade."),
				Ok<Maybe<string>>(None) =>
					Row(name, Mark.Different, $"Too old to say which it is. Home has {version}."),
				Failure f => Row(name, Mark.Unknown, f.ToString()),
			});
	}

	/// <summary>
	/// Return whether BIND is running.
	/// </summary>
	/// <param name="found">What was last found.</param>
	/// <returns>The row.</returns>
	internal static StatusRow Bind(SystemFound found) =>
		found.Bind.Match(
			fNone: () => Row("BIND", Mark.Unknown, "Not checked yet."),
			fSome: x => x.Match(
				fOk: bind => Row("BIND", Mark.Same, $"Running version {bind.Version}.", $"Started at {Time(bind.Started)}."),
				fFail: f => Row(
					"BIND",
					f.Kind == FailureKind.Unavailable ? Mark.NotServed : Mark.Unknown,
					f.ToString())));

	/// <summary>
	/// Return whether the relay lets in the addresses of the providers that zones use, and no others (#254).
	/// </summary>
	/// <param name="found">What was last found.</param>
	/// <param name="zones">Every zone.</param>
	/// <returns>
	/// The row, with what to run on the remote if they differ. It is green if the relay only lets in more than it needs
	/// to, and says nothing of that while an address is missing.
	/// </returns>
	internal static StatusRow LetIn(SystemFound found, Result<ImmutableArray<Zone>> zones)
	{
		const string name = "Providers let in";
		return found.Secondaries.Match(
			fNone: () => Row(name, Mark.Unknown, "Not checked yet."),
			fSome: x => x switch
			{
				Ok<Maybe<ImmutableArray<IPAddress>>>(Some<ImmutableArray<IPAddress>>(var letIn)) => zones.Match(
					fOk: all => LetIn(name, letIn, all),
					fFail: f => Row(name, Mark.Unknown, f.ToString())),
				Ok<Maybe<ImmutableArray<IPAddress>>>(None) =>
					Row(name, Mark.Unknown, "The remote is too old to say which addresses it lets in."),
				Failure f => Row(name, Mark.Unknown, f.ToString()),
			});
	}

	/// <summary>
	/// Return how many zones are up to date at home and at their providers. The registrar isn't counted, because it
	/// differs for as long as a migration takes.
	/// </summary>
	/// <param name="zones">Every zone.</param>
	/// <param name="pending">The zones that BIND has not been told about, some of which may have been removed.</param>
	/// <param name="seen">Returns what the last status check found about a zone, given its ID.</param>
	/// <returns>The row, with the worst mark of any zone.</returns>
	internal static StatusRow Zones(
		Result<ImmutableArray<Zone>> zones,
		Result<ImmutableArray<DomainName>> pending,
		Func<long, Maybe<Observation>> seen)
	{
		var marks = zones.Map(all => all
			.Select(x => (Zone: x, Mark: StatusView.Servers(x, seen(x.Id))))
			.ToImmutableArray());
		var urls = zones.UnwrapOr([]).ToDictionary(x => x.Name, x => Links.Zone(x.Id));
		ImmutableArray<Mark> each =
		[
			.. marks.Match(fOk: all => all.Select(x => x.Mark), fFail: _ => [Mark.Unknown]),
			.. pending.Match(
				fOk: names => names.IsEmpty ? Enumerable.Empty<Mark>() : [Mark.Different],
				fFail: _ => [Mark.Unknown]),
		];
		return new(
			"Zones",
			StatusView.Pill("", ZoneStatus.All(each)),
			[
				.. marks.Match(fOk: _ => [], fFail: f => ImmutableArray.Create(f.ToString())),
				.. pending.Match(fOk: _ => [], fFail: f => ImmutableArray.Create(f.ToString())),
			])
		{
			Zones =
			[
				.. marks.Match(fOk: Counts, fFail: _ => []),
				.. pending.Match(
					fOk: names => names.IsEmpty
						? []
						: ImmutableArray.Create(new ZonesLine(
							"BIND has not been told yet: ",
							Named(names.Select(x => (x, urls.GetValueOrNone(x)))))),
					fFail: _ => []),
			],
		};
	}

	/// <summary>
	/// Return this app's version, and how long it has been running.
	/// </summary>
	/// <param name="version">The version.</param>
	/// <param name="started">When it started.</param>
	/// <param name="now">The time.</param>
	/// <returns>The row.</returns>
	internal static StatusRow Rivendell(string version, DateTimeOffset started, DateTimeOffset now) =>
		Row("Rivendell", Mark.Same, $"Running version {version}.", $"Started at {Time(started)}, {Ago(now - started)}.");

	private static StatusRow LetIn(string name, ImmutableArray<IPAddress> letIn, ImmutableArray<Zone> zones)
	{
		ImmutableArray<(string Provider, ImmutableArray<IPAddress> Addresses)> used =
		[
			.. zones
				.SelectMany(x => x.Providers)
				.Select(x => x.Provider)
				.DistinctBy(x => x.Id)
				.Select(x => (x.Name, ProviderSetups.AtRelay(x))),
		];
		ImmutableArray<IPAddress> needed = [.. used.SelectMany(x => x.Addresses).Distinct()];
		ImmutableArray<IPAddress> missing = [.. needed.Except(letIn)];
		if (!missing.IsEmpty)
		{
			return Row(
				name,
				Mark.Different,
				[
					.. used
						.Select(x => (x.Provider, Blocked: string.Join(", ", x.Addresses.Intersect(missing))))
						.Where(x => x.Blocked.Length > 0)
						.Select(x => $"The relay doesn't let in {x.Provider} from {x.Blocked}."),
				]) with
			{
				Steps =
				[
					new(
						"On the remote, run this in Rivendell's folder.",
						[new("Command", $"./rv provider {string.Join(',', missing)}")]),
				],
			};
		}

		// the relay doesn't start without any address, so there is no line to suggest if none is needed
		return needed.IsEmpty ? Row(name, Mark.Same, "No zone needs any yet.")
			: !letIn.Except(needed).Any() ? Row(name, Mark.Same, "The relay lets in only the providers that zones use.")
			: Row(
				name,
				Mark.Same,
				"The relay lets in every provider that zones use, and some addresses that none of them needs.") with
			{
				// only from the addresses here, because a remote that is taken over could add its own to the others
				Steps =
				[
					new(
						"To tidy up, replace the SECONDARIES line in .env, in Rivendell's folder on the remote, with this.",
						[new("Line", $"SECONDARIES={string.Join(',', needed)}")]),
					new("Then run this there.", [new("Command", "docker compose up -d --wait")]),
				],
			};
	}

	// those that need looking at are named
	private static ImmutableArray<ZonesLine> Counts(ImmutableArray<(Zone Zone, Mark Mark)> zones)
	{
		return zones.IsEmpty
			? [new("There are no zones yet.", [])]
			: [.. Count(Mark.Same), .. Count(Mark.Different), .. Count(Mark.NotServed), .. Count(Mark.Unknown)];

		ImmutableArray<ZonesLine> Count(Mark mark)
		{
			ImmutableArray<Zone> found = [.. zones.Where(x => x.Mark == mark).Select(x => x.Zone)];
			var count = $"{Form.Text(found.Length)} {StatusView.Pill("", mark).Meaning}";
			return found.IsEmpty ? []
				: mark == Mark.Same ? [new(count, [])]
				: [new($"{count}: ", Named(found.Select(x => (x.Name, M.Wrap(Links.Zone(x.Id))))))];
		}
	}

	private static ImmutableArray<NamedZone> Named(IEnumerable<(DomainName Name, Maybe<string> Url)> zones) =>
		[.. zones.Select((x, i) => new NamedZone(i == 0 ? "" : ", ", ZonePages.Display(x.Name), x.Url))];

	private static ImmutableArray<string> LastAnswered(SystemFound found, Result<Maybe<HomeSeen>> home)
	{
		Maybe<HomeSeen> saved = home is Ok<Maybe<HomeSeen>>(var x) ? x : M.None;
		return found.LastAnswered.Match(fNone: () => saved.Map(y => y.At), fSome: y => M.Wrap(y))
			is Some<DateTimeOffset>(var at)
				? [$"It last answered at {Time(at)}."]
				: [];
	}

	private static string Time(DateTimeOffset at) =>
		at.ToString("u", F.DisplayCulture);

	private static string Ago(TimeSpan time) =>
		time switch
		{
			{ TotalDays: >= 1 } => Form.Count((uint)time.TotalDays, "day") + " ago",
			{ TotalHours: >= 1 } => Form.Count((uint)time.TotalHours, "hour") + " ago",
			{ TotalMinutes: >= 1 } => Form.Count((uint)time.TotalMinutes, "minute") + " ago",
			_ => "less than a minute ago",
		};

	private static StatusRow Row(string name, Mark mark, params ImmutableArray<string> details) =>
		new(name, Pill(mark), details);

	// the same marks as a zone's, but these parts have no serial to be out of date
	private static StatusPill Pill(Mark mark) =>
		StatusView.Pill("", mark) with
		{
			Meaning = mark switch
			{
				Mark.Same => "working",
				Mark.Different => "needs attention",
				Mark.NotServed => "not working",
				_ => "not known",
			},
		};
}

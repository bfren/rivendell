// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Data;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// View model for the activity page.
/// </summary>
/// <param name="Rows">What happened, newest first.</param>
/// <param name="Limit">How many rows are shown at most.</param>
public sealed record ActivityPage(ImmutableArray<ActivityRow> Rows, int Limit);

/// <summary>
/// One thing that happened.
/// </summary>
/// <param name="Time">When, in UTC.</param>
/// <param name="Zone">
/// The zone it happened to, without its trailing dot, or an empty string if it is about them all.
/// </param>
/// <param name="ZoneUrl">The zone's history, or <c>None</c> if there is no zone or it has been removed.</param>
/// <param name="What">What happened.</param>
public sealed record ActivityRow(string Time, string Zone, Maybe<string> ZoneUrl, string What);

/// <summary>
/// The activity page: new versions, removed zones and changes of status, across all zones.
/// </summary>
public static class GetActivity
{
	// shortcut: only the latest are shown and nothing is ever deleted, upgrade to pages and a limit on age if the
	// table grows past a few thousand rows (#181)

	/// <summary>
	/// How many entries the page shows.
	/// </summary>
	public const int Limit =
		200;

	/// <summary>
	/// Return what the activity page shows.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The view model, or a failure if the entries or the zones can't be read.</returns>
	public static Task<Result<ActivityPage>> HandleAsync(StatusDeps deps, CancellationToken ct) =>
		from entries in deps.Activity(ct)
		from zones in deps.Zones(ct)
		select new ActivityPage(
			[
				.. entries.Select(x => new ActivityRow(
					x.At.ToString("u", F.DisplayCulture),
					x.Zone.Map(ZonePages.Display).UnwrapOr(""),
					x.Zone
						.Bind(name => zones.FirstOrNone(zone => zone.Name == name))
						.Map(zone => Links.Zone(zone.Id, "/history")),
					x.What)),
			],
			Limit);

	/// <summary>
	/// Return the entry for a new version of a zone.
	/// </summary>
	/// <param name="zone">The zone as saved.</param>
	/// <param name="reason">Why, one of <see cref="PublishReason"/>.</param>
	/// <param name="now">The time.</param>
	/// <returns>The entry.</returns>
	internal static ActivityEntry NewVersion(Zone zone, string reason, DateTimeOffset now) =>
		new(now, zone.Name, $"New version with serial {Form.Text(zone.Serial)} ({reason})");
}

/// <summary>
/// Adds an entry to the activity when a status changes: the tunnel, home's address, the remote's version, BIND, and
/// each zone at home, at each nameserver and at the registrar.
/// A class and not a function, because it holds what each status last was. That is not saved, so a change made while
/// the app is stopped is not noticed.
/// </summary>
/// <param name="deps">Effects to call.</param>
/// <param name="save">Saves entries, all or none.</param>
public sealed class StatusLog(
	StatusDeps deps,
	Func<ImmutableArray<ActivityEntry>, CancellationToken, Task<Result<bool>>> save)
{
	/// <summary>
	/// How often to look.
	/// </summary>
	public static readonly TimeSpan Interval =
		TimeSpan.FromMinutes(1);

	private static readonly StatusPill NotKnown =
		StatusView.Pill("", Mark.Unknown);

	// what each status last was, when it was known
	private ImmutableDictionary<(Maybe<DomainName> Zone, string Name), string> known =
		ImmutableDictionary<(Maybe<DomainName>, string), string>.Empty;

	/// <summary>
	/// Look for changes until cancelled, starting at once. Call this once.
	/// </summary>
	/// <param name="interval">How long to wait between looks.</param>
	/// <param name="log">
	/// Called when the zones can't be loaded or an entry can't be saved. Both are tried again.
	/// </param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>A task that ends when cancelled.</returns>
	public async Task RunAsync(TimeSpan interval, Action<Failure> log, CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			// catches anything thrown, because an exception here would stop the whole app
			var result = await R.TryAsync(() => CheckAsync(ct)).BindAsync(x => x);
			if (!ct.IsCancellationRequested)
			{
				result.InspectFailure(log);
			}

			await Task.WhenAny(Task.Delay(interval, ct)); // WhenAny, so that stopping doesn't throw
		}
	}

	/// <summary>
	/// Look once, and save an entry for each status that is known and differs from when it was last known.
	/// </summary>
	/// <remarks>
	/// A status that isn't known changes nothing, or every new version would add entries: until the next check, nothing
	/// is known about it. So a nameserver that stops answering adds none, and neither does the first look at anything.
	/// </remarks>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>True, or a failure if the zones can't be loaded or the entries can't be saved.</returns>
	internal Task<Result<bool>> CheckAsync(CancellationToken ct) =>
		deps.Zones(ct).BindAsync(async zones =>
		{
			var found = deps.Found();
			var home = await deps.Home(ct);
			var now = deps.Now();
			ImmutableArray<(Maybe<DomainName> Zone, StatusRow Row)> rows =
			[
				(M.None, SystemView.Tunnel(found, home)),
				(M.None, SystemView.HomeAddress(found, home, now)),
				(M.None, SystemView.Remote(found, AppVersion.Current)),
				(M.None, SystemView.Bind(found)),
				.. zones.SelectMany(zone => StatusView.Card(zone, deps.Seen(zone.Id)).Rows
					.Select(row => (M.Wrap(zone.Name), row))),
			];

			// what is no longer there, such as a zone that was removed, is forgotten. Two rows can have one name, as a
			// provider with no addresses has only its own: the first that is known counts, or the same key twice
			// would throw at every look
			var next = rows
				.OrderBy(x => x.Row.Pill == NotKnown)
				.FilterMap(x => (x.Row.Pill == NotKnown
					? known.GetValueOrNone((x.Zone, x.Row.Name))
					: x.Row.Pill.Meaning).Map(meaning => KeyValuePair.Create((x.Zone, x.Row.Name), meaning)))
				.DistinctBy(x => x.Key)
				.ToImmutableDictionary();

			ImmutableArray<ActivityEntry> changes =
			[
				.. next
					.FilterMap(x => known.GetValueOrNone(x.Key)
						.Filter(was => was != x.Value)
						.Map(was => new ActivityEntry(now, x.Key.Zone, $"{x.Key.Name}: {x.Value}, was {was}")))
					.OrderBy(x => x.Zone.Map(zone => zone.Value).UnwrapOr(""), StringComparer.Ordinal)
					.ThenBy(x => x.What, StringComparer.Ordinal),
			];

			// only once they are saved, so that a change that couldn't be is found again
			return changes.IsEmpty
				? R.Wrap(true).Inspect(_ => known = next)
				: (await save(changes, ct)).Inspect(_ => known = next);
		});
}

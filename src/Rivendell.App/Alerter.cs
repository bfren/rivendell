// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// Effects that <see cref="Alerter"/> needs, and how patient it is with BIND.
/// </summary>
/// <param name="Zones">Loads every zone.</param>
/// <param name="Pending">Lists the zones BIND has not been told about.</param>
/// <param name="Loaded">Asks BIND for the serial of the file it has loaded for a zone.</param>
/// <param name="Seen">Returns what the last status check found about a zone, given its ID.</param>
/// <param name="NewestBackup">Returns when the newest backup was made, or <c>None</c> if there are none.</param>
/// <param name="Send">Sends an alert.</param>
/// <param name="Now">The time.</param>
/// <param name="BindLimit">How long BIND can be behind before an alert is sent.</param>
public sealed record AlertDeps(
	Func<CancellationToken, Task<Result<ImmutableArray<Zone>>>> Zones,
	Func<CancellationToken, Task<Result<ImmutableArray<DomainName>>>> Pending,
	Func<DomainName, CancellationToken, Task<Result<Maybe<uint>>>> Loaded,
	Func<long, Maybe<Observation>> Seen,
	Func<Result<Maybe<DateTimeOffset>>> NewestBackup,
	Func<string, CancellationToken, Task<Result<bool>>> Send,
	Func<DateTimeOffset> Now,
	TimeSpan BindLimit);

/// <summary>
/// Sends an alert when a zone has been wrong at BIND or at a provider for too long, or a provider's nameserver has not
/// answered for too long, or there has been no backup for too long, and another when it is right again.
/// A class and not a function, because it holds what is wrong and what it has sent. That is not saved, so after a restart
/// the time starts again, and an alert can be repeated.
/// </summary>
/// <param name="deps">Effects to call.</param>
public sealed class Alerter(AlertDeps deps)
{
	/// <summary>
	/// How often to look.
	/// </summary>
	public static readonly TimeSpan Interval =
		TimeSpan.FromMinutes(1);

	/// <summary>
	/// How long BIND can be behind before an alert is sent, unless the settings say otherwise. <see cref="Sync"/> tries
	/// again every minute, so by then it isn't going to put itself right.
	/// </summary>
	public static readonly TimeSpan DefaultBindLimit =
		TimeSpan.FromMinutes(10);

	/// <summary>
	/// How long a provider can be out of date before an alert is sent. One that missed being told of a change looks for
	/// itself only after the SOA refresh time, an hour.
	/// </summary>
	public static readonly TimeSpan ProviderLimit =
		TimeSpan.FromHours(4);

	/// <summary>
	/// How long a provider's nameserver can give no answer before an alert is sent: as long as
	/// <see cref="ProviderLimit"/>, but a time of its own, because it is another kind of trouble.
	/// </summary>
	public static readonly TimeSpan SilentLimit =
		ProviderLimit;

	/// <summary>
	/// How old the newest backup can be before an alert is sent. There is one every day, so this is half a day late.
	/// </summary>
	public static readonly TimeSpan BackupLimit =
		TimeSpan.FromHours(36);

	// ntfy refuses or cuts a message over 4096 bytes, and one that is refused would be tried again for ever
	private const int MaxLines =
		12;

	private ImmutableDictionary<Subject, Trouble> troubles =
		ImmutableDictionary<Subject, Trouble>.Empty;

	private enum Part
	{
		Told,
		Loaded,
		Provider,
		Answers,
		Home,
		Backup,
	}

	/// <summary>
	/// Look for what is wrong until cancelled, starting at once. Call this once.
	/// </summary>
	/// <param name="interval">How long to wait between looks.</param>
	/// <param name="log">Called when the zones can't be loaded or an alert can't be sent. Both are tried again.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>A task that ends when cancelled.</returns>
	public Task RunAsync(TimeSpan interval, Action<Failure> log, CancellationToken ct) =>
		Loop.RunAsync(CheckAsync, interval, log, ct);

	/// <summary>
	/// Look once, and send one alert with everything there is to say.
	/// </summary>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>True, or a failure if the zones can't be loaded or the alert can't be sent.</returns>
	internal Task<Result<bool>> CheckAsync(CancellationToken ct) =>
		deps.Zones(ct).BindAsync(async zones =>
		{
			var findings = await FindAsync(zones, ct);
			var now = deps.Now();

			// what is no longer there, such as a zone that was removed, is forgotten
			troubles = findings
				.FilterMap(x => Track(x, now).Map(trouble => KeyValuePair.Create(x.Subject, trouble)))
				.ToImmutableDictionary();

			ImmutableArray<Finding> due = [.. findings.Where(x => IsDue(x, now))];
			return due.IsEmpty
				? R.True
				: (await deps.Send(Message(due), ct)).Inspect(_ => troubles = due.Aggregate(troubles, MarkSent));
		});

	private static ImmutableDictionary<Subject, Trouble> MarkSent(
		ImmutableDictionary<Subject, Trouble> all,
		Finding sent) =>
		sent.IsWrong.IsTrue()
			? all.SetItem(sent.Subject, all[sent.Subject] with { Sent = true })
			: all.Remove(sent.Subject);

	private static string Message(ImmutableArray<Finding> due)
	{
		var lines = due.Take(MaxLines).Select(x =>
			x.Subject.Zone.Map(zone => $"{ZonePages.Display(zone)}: ").UnwrapOr("")
			+ (x.IsWrong.IsTrue() ? x.Problem : x.Solved));
		var more = due.Length - MaxLines;
		return string.Join('\n', more > 0 ? lines.Append($"And {Form.Text(more)} more.") : lines);
	}

	// if it isn't known whether something is still wrong, nothing changes. If it is right, it is kept only until that has
	// been sent
	private Maybe<Trouble> Track(Finding finding, DateTimeOffset now)
	{
		var before = troubles.GetValueOrNone(finding.Subject);
		return finding.IsWrong.Match(
			fNone: () => before,
			fSome: wrong => wrong
				? before.UnwrapOrElse(() => new(now, Sent: false))
				: before.Filter(x => x.Sent));
	}

	private bool IsDue(Finding finding, DateTimeOffset now) =>
		troubles.GetValueOrNone(finding.Subject).IsSomeAnd(trouble => finding.IsWrong.IsSomeAnd(wrong =>
			wrong ? !trouble.Sent && now - trouble.Since >= finding.Limit : trouble.Sent));

	private async Task<ImmutableArray<Finding>> FindAsync(ImmutableArray<Zone> zones, CancellationToken ct)
	{
		var pending = await deps.Pending(ct);
		var findings = ImmutableArray.CreateBuilder<Finding>();

		// first, because a long message is cut short, and these are about every zone
		findings.Add(Backup());
		findings.AddRange(Answers(zones));

		// BIND may not have been told that a zone was removed, so these can be of zones that are no longer there
		var names = zones.Select(x => x.Name)
			.Concat(pending.UnwrapOr([]))
			.Concat(troubles.Keys.Where(x => x.Part == Part.Told).FilterMap(x => x.Zone))
			.Distinct();
		findings.AddRange(names.Select(x => Told(x, pending)));

		foreach (var zone in zones)
		{
			findings.Add(Loaded(zone, pending, await deps.Loaded(zone.Name, ct)));
			findings.AddRange(zone.Providers
				.SelectMany(x => x.Provider.NsAddresses.Select(address => UpToDate(zone, x.Provider, address))));
		}

		return findings.ToImmutable();
	}

	// the time since a backup was made counts from then, also while the app was stopped. With none, as on a new
	// installation, it counts from the app's first look. A folder that can't be read counts as none, or nobody would be
	// told that the backups can't be watched (#236)
	private Finding Backup()
	{
		var newest = deps.NewestBackup().UnwrapOr(M.None);
		return new(
			new(Part.Backup, M.None, M.None),
			!newest.IsSomeAnd(x => deps.Now() - x < BackupLimit),
			newest is None ? BackupLimit : TimeSpan.Zero,
			$"Rivendell has seen no new backup of home for {Time(BackupLimit)}. The Backups page may say why.",
			"Home has been backed up.");
	}

	private Finding Told(DomainName zone, Result<ImmutableArray<DomainName>> pending) =>
		new(
			new(Part.Told, zone, M.None),
			pending.ToMaybe().Map(x => x.Contains(zone)),
			deps.BindLimit,
			$"BIND still hasn't been told about a change after {Time(deps.BindLimit)}.",
			"BIND has been told about the change.");

	// while BIND hasn't been told about a change, it can't have loaded it, and one alert is enough
	private Finding Loaded(Zone zone, Result<ImmutableArray<DomainName>> pending, Result<Maybe<uint>> loaded) =>
		new(
			new(Part.Loaded, zone.Name, M.None),
			pending.ToMaybe()
				.Filter(x => !x.Contains(zone.Name))
				.Bind(_ => loaded.ToMaybe())
				.Map(serial => !serial.IsSomeAnd(x => x == zone.Serial)),
			deps.BindLimit,
			$"BIND still hasn't loaded the latest zone file after {Time(deps.BindLimit)}. Its log says why.",
			"BIND has loaded the latest zone file.");

	// each nameserver has a time of its own. With one for the provider, either a nameserver that never answers would join
	// short delays at the others into a long one, or one that sometimes answers could be out of date for ever
	private Finding UpToDate(Zone zone, Provider provider, IPAddress address)
	{
		var mark = StatusView.Nameserver(zone, address, deps.Seen(zone.Id));
		var name = $"{provider.Name} {address}";
		return new(
			new(Part.Provider, zone.Name, new Nameserver(provider.Id, address)),
			mark == Mark.Unknown ? M.None : mark != Mark.Same,
			ProviderLimit,
			mark == Mark.NotServed
				? $"{name} still doesn't serve this zone after {Time(ProviderLimit)}."
				: $"{name} is still out of date after {Time(ProviderLimit)}.",
			$"{name} is up to date.");
	}

	// A nameserver has not answered if its own result is a failure in the last check of every zone that uses it,
	// whatever their marks are: one answer about any zone means that it answers, and while it has no result nothing is
	// known. So it has one time, and one alert, for all its zones. An IPv6 address is left out, as if it were not
	// there: the containers have no IPv6, so it never answers home, however well the nameserver works.
	//
	// If none of them answers, the likely cause is home's own connection, which has a time and an alert of its own.
	// This then says nothing about any one nameserver: a time that has started for one is forgotten, and starts again
	// when another answers, so that those still silent after home is back are not sent at once. An alert already sent
	// for one is kept, to be neither repeated nor ended. A nameserver that is the only one is no different, because
	// nothing can tell the two causes apart, so its alert is the one about home.
	//
	// shortcut: each round in which none answers puts off the alert about one that never does, upgrade if home's
	// connection drops for minutes at a time, several times a day (#173)
	private ImmutableArray<Finding> Answers(ImmutableArray<Zone> zones)
	{
		ImmutableArray<(Subject Subject, string Name, Maybe<bool> IsSilent)> servers =
		[
			.. zones
				.SelectMany(zone => zone.Providers.SelectMany(x => x.Provider.NsAddresses
					.Where(address => address.AddressFamily == AddressFamily.InterNetwork) // home has no IPv6 (#67)
					.Select(address => (
						Server: new Nameserver(x.Provider.Id, address),
						x.Provider.Name,
						Result: deps.Seen(zone.Id).Bind(seen => seen.Nameservers.GetValueOrNone(address))))))
				.GroupBy(x => x.Server)
				.Select(x => (
					new Subject(Part.Answers, M.None, x.Key),
					$"{x.First().Name} {x.Key.Address}",
					AllSilent([.. x.FilterMap(y => y.Result).Select(y => y is Failure)]))),
		];
		if (servers.IsEmpty)
		{
			return []; // so that an alert about home is forgotten with the last nameserver
		}

		var none = AllSilent([.. servers.FilterMap(x => x.IsSilent)]);
		var noneAnswers = none.IsTrue();
		return
		[
			new(
				new(Part.Home, M.None, M.None),
				none,
				SilentLimit,
				$"None of the providers' nameservers has answered for {Time(SilentLimit)}. Home may be offline.",
				"A provider's nameserver is answering again, so home is online."),
			.. servers
				.Where(x => !noneAnswers || troubles.GetValueOrNone(x.Subject).IsSomeAnd(trouble => trouble.Sent))
				.Select(x => new Finding(
					x.Subject,
					x.IsSilent,
					SilentLimit,
					$"{x.Name} still hasn't answered after {Time(SilentLimit)}.",
					$"{x.Name} is answering again.")),
		];
	}

	// None if nothing is known
	private static Maybe<bool> AllSilent(ImmutableArray<bool> silent) =>
		silent.IsEmpty ? M.None : silent.All(x => x);

	private static string Time(TimeSpan time) =>
		time.TotalHours >= 1
			? Form.Count((uint)time.TotalHours, "hour")
			: Form.Count((uint)time.TotalMinutes, "minute");

	// one thing that can be wrong, with the zone and the nameserver if it is about one
	private sealed record Subject(Part Part, Maybe<DomainName> Zone, Maybe<Nameserver> Server);

	private sealed record Nameserver(long ProviderId, IPAddress Address);

	// something that is wrong, or that has been put right but not yet said to be
	private sealed record Trouble(DateTimeOffset Since, bool Sent);

	// IsWrong is None if it couldn't be checked
	private sealed record Finding(Subject Subject, Maybe<bool> IsWrong, TimeSpan Limit, string Problem, string Solved);
}

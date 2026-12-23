// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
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
/// <param name="Send">Sends an alert.</param>
/// <param name="Now">The time.</param>
/// <param name="BindLimit">How long BIND can be behind before an alert is sent.</param>
public sealed record AlertDeps(
	Func<CancellationToken, Task<Result<ImmutableArray<Zone>>>> Zones,
	Func<CancellationToken, Task<Result<ImmutableArray<DomainName>>>> Pending,
	Func<DomainName, CancellationToken, Task<Result<Maybe<uint>>>> Loaded,
	Func<long, Maybe<Observation>> Seen,
	Func<string, CancellationToken, Task<Result<bool>>> Send,
	Func<DateTimeOffset> Now,
	TimeSpan BindLimit);

/// <summary>
/// Sends an alert when a zone has been wrong at BIND or at a provider for too long, and another when it is right again.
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
	}

	/// <summary>
	/// Look for what is wrong until cancelled, starting at once. Call this once.
	/// </summary>
	/// <param name="interval">How long to wait between looks.</param>
	/// <param name="log">Called when the zones can't be loaded or an alert can't be sent. Both are tried again.</param>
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
		// the nameservers of a provider with the same thing to say share a line
		ImmutableArray<string> all =
		[
			.. due
				.GroupBy(
					x => $"{ZonePages.Display(x.Subject.Zone)}: {(x.IsWrong.IsTrue() ? x.Problem : x.Solved)}",
					x => x.Subject.Server)
				.Select(x => WithAddresses(x.Key, [.. x.Values().Select(server => server.Address)])),
		];
		var more = all.Length - MaxLines;
		return string.Join('\n', more > 0 ? all.Take(MaxLines).Append($"And {Form.Text(more)} more.") : all);

		static string WithAddresses(string line, ImmutableArray<IPAddress> addresses) =>
			addresses.IsEmpty ? line : $"{line.TrimEnd('.')} ({string.Join(", ", addresses)}).";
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

		// BIND may not have been told that a zone was removed, so these can be of zones that are no longer there
		var names = zones.Select(x => x.Name)
			.Concat(pending.UnwrapOr([]))
			.Concat(troubles.Keys.Where(x => x.Part == Part.Told).Select(x => x.Zone))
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
		return new(
			new(Part.Provider, zone.Name, new Nameserver(provider.Id, address)),
			mark == Mark.Unknown ? M.None : mark != Mark.Same,
			ProviderLimit,
			mark == Mark.NotServed
				? $"{provider.Name} still doesn't serve this zone after {Time(ProviderLimit)}."
				: $"{provider.Name} is still out of date after {Time(ProviderLimit)}.",
			$"{provider.Name} is up to date.");
	}

	private static string Time(TimeSpan time) =>
		time.TotalHours >= 1
			? Form.Count((uint)time.TotalHours, "hour")
			: Form.Count((uint)time.TotalMinutes, "minute");

	// one thing that can be wrong, and the nameserver if it is about one
	private sealed record Subject(Part Part, DomainName Zone, Maybe<Nameserver> Server);

	private sealed record Nameserver(long ProviderId, IPAddress Address);

	// something that is wrong, or that has been put right but not yet said to be
	private sealed record Trouble(DateTimeOffset Since, bool Sent);

	// IsWrong is None if it couldn't be checked
	private sealed record Finding(Subject Subject, Maybe<bool> IsWrong, TimeSpan Limit, string Problem, string Solved);
}

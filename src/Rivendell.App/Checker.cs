// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using System.Threading.Channels;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// What a status check found about a zone. It is compared with the zone when it is shown, so a change made since then
/// is taken into account.
/// </summary>
/// <param name="Serial">The zone's serial in the database when it was checked.</param>
/// <param name="Home">The serial home BIND served (see <see cref="ZoneStatus"/>).</param>
/// <param name="Nameservers">The serial each provider address served.</param>
/// <param name="Registrar">The nameservers the parent zone listed.</param>
/// <param name="At">When the check finished.</param>
public sealed record Observation(
	uint Serial,
	Result<Maybe<uint>> Home,
	ImmutableDictionary<IPAddress, Result<Maybe<uint>>> Nameservers,
	Result<ImmutableArray<DomainName>> Registrar,
	DateTimeOffset At);

/// <summary>
/// Effects that <see cref="Checker"/> needs.
/// </summary>
/// <param name="Zones">Loads every zone.</param>
/// <param name="HomeSerial">Asks home BIND for a zone's serial.</param>
/// <param name="Serial">Asks a provider's nameserver for a zone's serial.</param>
/// <param name="Delegation">Asks a zone's parent which nameservers it lists.</param>
/// <param name="Now">The time.</param>
public sealed record CheckDeps(
	Func<CancellationToken, Task<Result<ImmutableArray<Zone>>>> Zones,
	Func<DomainName, CancellationToken, Task<Result<Maybe<uint>>>> HomeSerial,
	Func<IPAddress, DomainName, CancellationToken, Task<Result<Maybe<uint>>>> Serial,
	Func<DomainName, CancellationToken, Task<Result<ImmutableArray<DomainName>>>> Delegation,
	Func<DateTimeOffset> Now);

/// <summary>
/// Checks whether home BIND, the providers and the registrar are up to date (design §4.8). A class and not a function,
/// because it holds what it last found. That is not saved, as a restart soon finds it again.
/// </summary>
/// <param name="deps">Effects to call.</param>
public sealed class Checker(CheckDeps deps)
{
	/// <summary>
	/// How often to check every zone.
	/// </summary>
	public static readonly TimeSpan Interval =
		TimeSpan.FromMinutes(1);

	/// <summary>
	/// How long to wait after a publish. BIND waits 5 seconds before it notifies the providers, which then need time to
	/// copy the zone, so a check made at once would always find them out of date.
	/// </summary>
	public static readonly TimeSpan SettleTime =
		TimeSpan.FromSeconds(10);

	// holds one request, because one check covers every change made before it
	private readonly Channel<bool> requests =
		Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

	// replaced as a whole, so a page can read it during a check
	private volatile ImmutableDictionary<long, Observation> found =
		ImmutableDictionary<long, Observation>.Empty;

	/// <summary>
	/// Ask for a check soon, without waiting for it.
	/// </summary>
	public void Request() =>
		requests.Writer.TryWrite(true);

	/// <summary>
	/// Return what the last check found about a zone.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <returns>What it found, or <c>None</c> if the zone has not been checked since the app started.</returns>
	public Maybe<Observation> Find(long zoneId) =>
		found.GetValueOrNone(zoneId);

	/// <summary>
	/// Check every zone until cancelled, starting at once. Call this once.
	/// </summary>
	/// <param name="interval">How long to wait between checks.</param>
	/// <param name="settle">How long to wait after <see cref="Request"/> is called.</param>
	/// <param name="log">Called when the zones can't be loaded. A failed lookup is kept, to be shown.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>A task that ends when cancelled.</returns>
	public async Task RunAsync(TimeSpan interval, TimeSpan settle, Action<Failure> log, CancellationToken ct)
	{
		var requested = requests.Reader.WaitToReadAsync(ct).AsTask();
		while (!ct.IsCancellationRequested)
		{
			// catches anything thrown, because an exception here would stop the whole app
			var result = await R
				.TryAsync(() => deps.Zones(ct).BindAsync(zones => CheckAsync(zones, ct)))
				.BindAsync(x => x);
			if (!ct.IsCancellationRequested)
			{
				result.InspectFailure(log);
			}

			await Task.WhenAny(requested, Task.Delay(interval, ct));
			if (requested.IsCompletedSuccessfully)
			{
				requests.Reader.TryRead(out _); // before the wait, so a change made during it gets a check of its own
				await Task.WhenAny(Task.Delay(settle, ct)); // WhenAny, so that stopping doesn't throw
				requested = requests.Reader.WaitToReadAsync(ct).AsTask();
			}
		}
	}

	private async Task<Result<bool>> CheckAsync(ImmutableArray<Zone> zones, CancellationToken ct)
	{
		foreach (var zone in zones)
		{
			var seen = await CheckAsync(zone, ct);
			if (ct.IsCancellationRequested)
			{
				break; // what was found is only that it was stopped
			}

			found = found.SetItem(zone.Id, seen);
		}

		return true;
	}

	// at the same time, because each that doesn't answer takes a few seconds
	private async Task<Observation> CheckAsync(Zone zone, CancellationToken ct)
	{
		var home = deps.HomeSerial(zone.Name, ct);
		var registrar = deps.Delegation(zone.Name, ct);
		var nameservers = await Task.WhenAll(zone.Providers
			.SelectMany(x => x.Provider.NsAddresses)
			.Distinct()
			.Select(async x => KeyValuePair.Create(x, await deps.Serial(x, zone.Name, ct))));

		return new(zone.Serial, await home, nameservers.ToImmutableDictionary(), await registrar, deps.Now());
	}
}

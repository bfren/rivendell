// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// Effects that <see cref="Ddns"/> needs.
/// </summary>
/// <param name="Endpoints">Asks the relay where home's tunnel comes from.</param>
/// <param name="ReplaceLast">Saves the address just seen, and returns the one seen before it.</param>
/// <param name="Zones">Loads every zone.</param>
/// <param name="Publish">Makes a change, as <see cref="Publisher.PublishAsync"/> does.</param>
public sealed record DdnsDeps(
	Func<CancellationToken, Task<Result<string>>> Endpoints,
	Func<IPAddress, CancellationToken, Task<Result<Maybe<IPAddress>>>> ReplaceLast,
	Func<CancellationToken, Task<Result<ImmutableArray<Zone>>>> Zones,
	Func<PublishRequest, Task<Result<Published>>> Publish);

/// <summary>
/// Keeps the records that follow home's address up to date (design §5.1).
/// </summary>
public static class Ddns
{
	/// <summary>
	/// How often to ask for the address.
	/// </summary>
	public static readonly TimeSpan Interval =
		TimeSpan.FromMinutes(1);

	/// <summary>
	/// Check until cancelled, starting at once.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="interval">How long to wait between checks.</param>
	/// <param name="log">Called with each failure.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>A task that ends when cancelled.</returns>
	public static async Task RunAsync(DdnsDeps deps, TimeSpan interval, Action<Failure> log, CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			// catches anything thrown, because an exception here would stop the whole app
			var result = await R.TryAsync(() => CheckAsync(deps, ct)).BindAsync(x => x);
			if (ct.IsCancellationRequested)
			{
				break; // it failed only because it was stopped
			}

			var failures = result switch
			{
				Ok<ImmutableArray<Failure>>(var notPublished) => notPublished,
				Failure failure => [failure],
			};
			foreach (var failure in failures)
			{
				log(failure);
			}

			await Task.WhenAny(Task.Delay(interval, ct)); // WhenAny, so that stopping doesn't throw
		}
	}

	/// <summary>
	/// Ask for home's address once, and publish each zone with a record that should hold it and doesn't. Records are
	/// compared every time, not only when the address changes, because restoring a zone brings back an old address.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// Why any of the zones could not be published, or a failure if the address could not be found or compared. An
	/// address that was not the last one seen is only remembered, in case it is wrong.
	/// </returns>
	internal static Task<Result<ImmutableArray<Failure>>> CheckAsync(DdnsDeps deps, CancellationToken ct) =>
		from endpoints in deps.Endpoints(ct)
		from address in HomeIp.Read(endpoints).AsTask()
		from last in deps.ReplaceLast(address, ct)
		from zones in last.IsSomeAnd(x => x.Equals(address))
			? deps.Zones(ct)
			: R.Wrap(ImmutableArray<Zone>.Empty).AsTask()
		from failures in R.TryAsync(() => PublishAsync(zones, address, deps))
		select failures;

	// all queued before any is waited for, so one that fails doesn't stop the others
	private static async Task<ImmutableArray<Failure>> PublishAsync(
		ImmutableArray<Zone> zones,
		IPAddress address,
		DdnsDeps deps)
	{
		var results = await Task.WhenAll(zones
			.Where(x => HomeIp.IsOutOfDate(x, address))
			.Select(x => deps.Publish(
				new EditZone(x.Id, zone => HomeIp.Update(zone, address), PublishReason.Ddns))));
		return [.. results.Failures()];
	}
}

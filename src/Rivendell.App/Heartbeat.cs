// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Data;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// Effects that <see cref="Heartbeat"/> needs.
/// </summary>
/// <param name="Zones">Loads every zone.</param>
/// <param name="History">Lists the snapshots of the zone with an ID.</param>
/// <param name="Publish">Makes a change, as <see cref="Publisher.PublishAsync"/> does.</param>
/// <param name="Now">The time.</param>
public sealed record HeartbeatDeps(
	Func<CancellationToken, Task<Result<ImmutableArray<Zone>>>> Zones,
	Func<long, CancellationToken, Task<Result<ImmutableArray<Snapshot>>>> History,
	Func<PublishRequest, Task<Result<Published>>> Publish,
	Func<DateTimeOffset> Now);

/// <summary>
/// Gives a zone that nobody has changed for a while a new serial. A provider that has stopped checking the zone then
/// shows as out of date, and <see cref="Alerter"/> says so. Without this it would look up to date until the zone
/// expired there (#151).
/// </summary>
public static class Heartbeat
{
	/// <summary>
	/// How often to look for zones that need a new serial. The shortest wait for one is far longer.
	/// </summary>
	public static readonly TimeSpan Interval =
		TimeSpan.FromHours(1);

	/// <summary>
	/// Look until cancelled, starting at once.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="interval">How long to wait between looks.</param>
	/// <param name="log">Called with each failure.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>A task that ends when cancelled.</returns>
	public static async Task RunAsync(HeartbeatDeps deps, TimeSpan interval, Action<Failure> log, CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			// catches anything thrown, because an exception here would stop the whole app
			var result = await R.TryAsync(() => CheckAsync(deps, ct)).BindAsync(x => x);
			if (ct.IsCancellationRequested)
			{
				break; // it failed only because it was stopped
			}

			foreach (var failure in result.UnwrapOrElse(f => [f]))
			{
				log(failure);
			}

			await Task.WhenAny(Task.Delay(interval, ct)); // WhenAny, so that stopping doesn't throw
		}
	}

	/// <summary>
	/// Look once, and publish each zone that <see cref="Serial.IsStale"/> with a new serial and no other change. After
	/// the app has been off for a long time that can be every zone, each in its turn.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// Why any of the zones could not be read or published, or a failure if the zones could not be loaded. Each of
	/// those is tried again at the next look.
	/// </returns>
	internal static Task<Result<ImmutableArray<Failure>>> CheckAsync(HeartbeatDeps deps, CancellationToken ct) =>
		deps.Zones(ct).BindAsync(async zones =>
		{
			var failures = ImmutableArray.CreateBuilder<Failure>();
			foreach (var zone in zones)
			{
				var raised = await deps.History(zone.Id, ct).BindAsync(history =>
					Serial.IsStale(zone, Since(zone, history), deps.Now())
						? deps.Publish(new RaiseSerial(zone.Id, zone.Serial)).MapAsync(_ => true)
						: R.False.AsTask());
				raised.InspectFailure(failures.Add);
			}

			return R.Wrap(failures.ToImmutable());
		});

	// the oldest, because restoring a version that changes only comments adds a snapshot with the same serial (#136)
	private static Maybe<DateTimeOffset> Since(Zone zone, ImmutableArray<Snapshot> history) =>
		history.Where(x => x.Serial == zone.Serial).Select(x => x.CreatedAt).Order().FirstOrNone();
}

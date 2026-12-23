// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// Makes the files match the database, and tells BIND about changes it has not been told about. Needed after a crash
/// in the middle of a publish, when the database has been restored from a backup, and when BIND could not be reached.
/// </summary>
public static class Sync
{
	/// <summary>
	/// Put right whatever is out of step. When nothing is, this only reads.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="log">Called with each failure. The zones it doesn't affect are still done.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>A task that ends when everything has been tried.</returns>
	public static async Task RunAsync(PublishDeps deps, Action<Failure> log, CancellationToken ct)
	{
		switch (await deps.Zones(ct))
		{
			case Ok<ImmutableArray<Zone>>(var zones):
				await RunAsync(zones, deps, log, ct);
				break;
			case Failure failure:
				log(failure);
				break;
		}
	}

	private static async Task RunAsync(
		ImmutableArray<Zone> zones,
		PublishDeps deps,
		Action<Failure> log,
		CancellationToken ct)
	{
		foreach (var zone in zones)
		{
			(await PutZoneAsync(zone, deps, ct)).InspectFailure(log);
		}

		var newConf = (await PutConfAsync(zones, deps, ct)).InspectFailure(log);
		var pending = (await deps.Pending(ct)).InspectFailure(log).UnwrapOr([]);
		if (pending.IsEmpty && !newConf.IsTrue())
		{
			return;
		}

		// always reconfig: a zone may be pending because this is what failed
		if (await deps.Reconfig(ct) is Failure failure)
		{
			log(failure);
			return;
		}

		foreach (var name in pending)
		{
			var removed = !zones.Any(x => x.Name == name);
			(await FinishAsync(name, removed, deps, ct)).InspectFailure(log);
		}
	}

	// a zone may be pending only because of zones.conf, and reloading a file that is the same notifies nobody (#136)
	private static Task<Result<bool>> FinishAsync(
		DomainName zone,
		bool removed,
		PublishDeps deps,
		CancellationToken ct) =>
		removed
			? Publish.FinishAsync(zone, removed, deps, ct)
			: from reloaded in deps.Reload(zone, ct)
			  from notified in deps.Notify(zone, ct)
			  from cleared in deps.ClearPending(zone, ct)
			  select cleared;

	// marked as pending first, so that a crash after the file is in place can't lose the reload
	private static Task<Result<bool>> PutZoneAsync(Zone zone, PublishDeps deps, CancellationToken ct) =>
		from text in R.Try(() => ZoneFile.Render(zone)).AsTask()
		from current in deps.ZoneIsCurrent(zone.Name, text, ct)
		from put in current
			? R.False.AsTask()
			: deps.MarkPending(zone.Name, ct).BindAsync(_ => deps.PutZone(zone.Name, text, ct)).MapAsync(_ => true)
		select put;

	private static Task<Result<bool>> PutConfAsync(
		ImmutableArray<Zone> zones,
		PublishDeps deps,
		CancellationToken ct) =>
		from current in deps.ConfIsCurrent(zones, ct)
		from put in current
			? R.False.AsTask()
			: zones.Select(x => deps.MarkPending(x.Name, ct)).CollectAsync()
				.BindAsync(_ => deps.PutConf(zones, ct))
				.BindAsync(deps.Discard)
		select put;
}

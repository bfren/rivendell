// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Rivendell.Bind;
using Rivendell.Data;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// A change to make and publish. Send it to <see cref="Publisher.PublishAsync"/>.
/// </summary>
public closed record PublishRequest;

/// <summary>
/// Add a zone.
/// </summary>
/// <param name="Zone">The zone. Its ID is ignored, and its serial is the lowest that the next can follow.</param>
/// <param name="Reason">Why, one of <see cref="PublishReason"/>.</param>
public sealed record AddZone(Zone Zone, string Reason) : PublishRequest;

/// <summary>
/// Change a zone: its records, SOA, DNSSEC state or which providers serve it. It is published only if its zone file
/// changes or it has a new key.
/// </summary>
/// <param name="ZoneId">The zone's ID.</param>
/// <param name="Apply">
/// Returns the zone with the change made, or a failure to change nothing. It is given the zone as it is when its turn
/// comes, so it must change that and not a copy loaded earlier. It can't change the name.
/// </param>
/// <param name="Reason">Why, one of <see cref="PublishReason"/>.</param>
public sealed record EditZone(long ZoneId, Func<Zone, Result<Zone>> Apply, string Reason) : PublishRequest;

/// <summary>
/// Publish a zone as it is with a new serial, so that a provider that has stopped checking it shows as out of date.
/// </summary>
/// <param name="ZoneId">The zone's ID.</param>
/// <param name="Serial">
/// The serial that is too old. If the zone has another when its turn comes, a change has already given it a new one,
/// and nothing is published.
/// </param>
public sealed record RaiseSerial(long ZoneId, uint Serial) : PublishRequest;

/// <summary>
/// Remove a zone, with its history. Its delegation must have gone from the registrar first.
/// </summary>
/// <param name="ZoneId">The zone's ID.</param>
public sealed record RemoveZone(long ZoneId) : PublishRequest;

/// <summary>
/// Add a provider. No zone uses it yet, so nothing is published.
/// </summary>
/// <param name="Provider">The provider. Its ID is ignored.</param>
public sealed record AddProvider(Provider Provider) : PublishRequest;

/// <summary>
/// Change a provider, and publish every zone whose file that changes. If one of them can't be published, nothing
/// changes.
/// </summary>
/// <param name="ProviderId">The provider's ID.</param>
/// <param name="Apply">
/// Returns the provider with the change made, or a failure to change nothing. It is given the provider as it is when
/// its turn comes, so it must change that and not a copy loaded earlier. The ID it returns is ignored. The change is
/// validated only as part of the zones that use the provider.
/// </param>
public sealed record EditProvider(long ProviderId, Func<Provider, Result<Provider>> Apply) : PublishRequest;

/// <summary>
/// Take a provider off every zone that uses it, publish them, and delete it. If one of them can't be published, nothing
/// changes. It is refused if it is the only provider, or the only one of any zone.
/// </summary>
/// <param name="ProviderId">The provider's ID.</param>
public sealed record DeleteProvider(long ProviderId) : PublishRequest;

/// <summary>
/// Why a zone was published, as kept in its history.
/// </summary>
public static class PublishReason
{
	/// <summary>Someone changed it.</summary>
	public const string Edit = "edit";

	/// <summary>The home IP changed. Those waiting for the same zone become one publish.</summary>
	public const string Ddns = "ddns";

	/// <summary>An earlier version was restored.</summary>
	public const string Restore = "restore";

	/// <summary>It was imported.</summary>
	public const string Import = "import";

	/// <summary>A provider that serves it changed, or was deleted.</summary>
	public const string Provider = "provider";

	/// <summary>Nothing changed, but it had gone too long without a new serial (#151).</summary>
	public const string Heartbeat = "heartbeat";

	/// <summary>
	/// Return what a reason means, for someone who sees it in a zone's history.
	/// </summary>
	/// <param name="reason">The reason.</param>
	/// <returns>A sentence or two, or <c>None</c> if it isn't one of these.</returns>
	public static Maybe<string> Meaning(string reason) =>
		reason switch
		{
			Edit => "Someone changed the zone in Rivendell.",
			// not that it changed, because restoring an old address has the same reason
			Ddns => "Records that use the home IP address were updated to match it.",
			Restore => "Someone restored an earlier version.",
			Import => "The zone was imported from a zone file.",
			Provider => "A DNS provider that serves the zone was changed or deleted.",
			Heartbeat =>
				"Nothing changed. A zone that goes a while without a change gets a new serial, to check that the " +
				"providers are still picking up updates.",
			_ => M.None,
		};
}

/// <summary>
/// Problems held in the arguments of a <see cref="Failure"/>, so that it can still say which record and field each one
/// is about.
/// </summary>
/// <param name="Items">The problems.</param>
public sealed record Problems(ImmutableArray<Problem> Items)
{
	/// <summary>
	/// Return the problems that a failure holds.
	/// </summary>
	/// <param name="failure">The failure.</param>
	/// <returns>The problems, or one about nothing in particular with the failure's message if it holds none.</returns>
	public static ImmutableArray<Problem> In(Failure failure) =>
		[
			.. failure.Args.OfType<Problems>().SelectMany(x => x.Items)
				.DefaultIfEmpty(new(M.None, string.Empty, failure.ToString())),
		];

	/// <summary>
	/// Return the messages.
	/// </summary>
	/// <returns>The messages, with a space between them.</returns>
	public override string ToString() =>
		string.Join(" ", Items.Select(x => x.Message));
}

/// <summary>
/// A change that has been saved.
/// </summary>
/// <param name="Zones">
/// The zones as saved, whether or not they had to be published, or the one removed, as it was before. There is one for
/// each change to a zone, and any number, including none, for a change to a provider.
/// </param>
/// <param name="Warnings">Problems with them that don't block publishing.</param>
/// <param name="NotReloaded">
/// Why BIND has not been told about every zone yet, if it hasn't: the first failure, if there were several. The change
/// is kept, and telling BIND is tried again later.
/// </param>
public sealed record Published(
	ImmutableArray<Zone> Zones,
	ImmutableArray<Problem> Warnings,
	Maybe<Failure> NotReloaded);

/// <summary>
/// A change that is saved, before BIND is told.
/// </summary>
/// <param name="Zones">The zones as saved, or the one removed, as it was before.</param>
/// <param name="Warnings">Problems with them that don't block publishing.</param>
/// <param name="Removed">Whether it was a removal.</param>
/// <param name="NewConf">Whether <c>zones.conf</c> changed too.</param>
/// <param name="ToFinish">The zones to reload, or whose files to delete.</param>
/// <param name="ToReconfigure">
/// The zones that are pending only until BIND has read <c>zones.conf</c> and notified their providers, because their
/// files are the same.
/// </param>
public sealed record Saved(
	ImmutableArray<Zone> Zones,
	ImmutableArray<Problem> Warnings,
	bool Removed,
	bool NewConf,
	ImmutableArray<DomainName> ToFinish,
	ImmutableArray<DomainName> ToReconfigure);

/// <summary>
/// Effects that <see cref="Publish"/> and <see cref="Sync"/> need.
/// </summary>
/// <param name="Save">Runs a function in a transaction, as <see cref="Db.WriteAsync"/> does.</param>
/// <param name="Zones">Loads every zone.</param>
/// <param name="Pending">Lists the zones BIND has not been told about.</param>
/// <param name="MarkPending">Adds a zone to that list.</param>
/// <param name="ClearPending">Takes a zone off it.</param>
/// <param name="ZoneIsCurrent">Checks whether a zone's file holds the given text.</param>
/// <param name="PutZone">Checks a zone file and puts it in place.</param>
/// <param name="ConfIsCurrent">Checks whether <c>zones.conf</c> is right for the given zones.</param>
/// <param name="PutConf">Renders <c>zones.conf</c>, checks it and puts it in place.</param>
/// <param name="Undo">Puts back what a file replaced.</param>
/// <param name="Discard">Deletes what a file replaced.</param>
/// <param name="RemoveFiles">Deletes the files of a removed zone.</param>
/// <param name="Reconfig">Makes BIND read <c>zones.conf</c>.</param>
/// <param name="Reload">Makes BIND read a zone's file.</param>
/// <param name="Notify">Makes BIND tell a zone's providers its serial.</param>
/// <param name="MakeKey">Makes the key for a provider to copy a zone with.</param>
/// <param name="RequestCheck">Asks for a status check, without waiting for it.</param>
/// <param name="Now">The time.</param>
public sealed record PublishDeps(
	Func<Func<SqliteTransaction, Task<Result<Saved>>>, CancellationToken, Task<Result<Saved>>> Save,
	Func<CancellationToken, Task<Result<ImmutableArray<Zone>>>> Zones,
	Func<CancellationToken, Task<Result<ImmutableArray<DomainName>>>> Pending,
	Func<DomainName, CancellationToken, Task<Result<bool>>> MarkPending,
	Func<DomainName, CancellationToken, Task<Result<bool>>> ClearPending,
	Func<DomainName, string, CancellationToken, Task<Result<bool>>> ZoneIsCurrent,
	Func<DomainName, string, CancellationToken, Task<Result<Swap>>> PutZone,
	Func<ImmutableArray<Zone>, CancellationToken, Task<Result<bool>>> ConfIsCurrent,
	Func<ImmutableArray<Zone>, CancellationToken, Task<Result<Swap>>> PutConf,
	Func<Swap, Result<bool>> Undo,
	Func<Swap, Result<bool>> Discard,
	Func<DomainName, Result<bool>> RemoveFiles,
	Func<CancellationToken, Task<Result<bool>>> Reconfig,
	Func<DomainName, CancellationToken, Task<Result<bool>>> Reload,
	Func<DomainName, CancellationToken, Task<Result<bool>>> Notify,
	Func<ProviderKind, DomainName, Result<TsigKey>> MakeKey,
	Action RequestCheck,
	Func<DateTimeOffset> Now);

/// <summary>
/// Makes one change and puts it in front of BIND. Only <see cref="Publisher"/> calls this, so that two
/// never overlap.
/// </summary>
public static class Publish
{
	/// <summary>
	/// Make a change, publish it and tell BIND.
	/// </summary>
	/// <param name="request">The change.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The change, or a failure if it could not be saved. After a failure, the database and the files are as they
	/// were. If only telling BIND failed, the change is kept and <see cref="Published.NotReloaded"/> says why.
	/// </returns>
	public static async Task<Result<Published>> HandleAsync(
		PublishRequest request,
		PublishDeps deps,
		CancellationToken ct)
	{
		// outside the transaction, because the commit can fail after the files are in place
		var swaps = new Stack<Swap>();

		Result<Published> result = await deps.Save(tx => SaveAsync(tx, request, deps, swaps, ct), ct) switch
		{
			Ok<Saved>(var saved) => new Published(
				saved.Zones, saved.Warnings, await DiscardAndTellBindAsync(swaps, saved, deps, ct)),
			Failure failure => UndoAll(swaps, deps, failure),
		};
		result.Inspect(_ => deps.RequestCheck());
		return result;
	}

	/// <summary>
	/// Finish a change that BIND's configuration already holds: reload the zone, or delete its files if it has been
	/// removed, and take it off the pending list.
	/// </summary>
	/// <param name="zone">The zone name.</param>
	/// <param name="removed">Whether the zone has been removed.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>True, or a failure, after which the zone is still pending.</returns>
	internal static Task<Result<bool>> FinishAsync(
		DomainName zone,
		bool removed,
		PublishDeps deps,
		CancellationToken ct) =>
		from done in removed ? deps.RemoveFiles(zone).AsTask() : deps.Reload(zone, ct)
		from cleared in deps.ClearPending(zone, ct)
		select cleared;

	private static Task<Maybe<Failure>> DiscardAndTellBindAsync(
		Stack<Swap> swaps,
		Saved saved,
		PublishDeps deps,
		CancellationToken ct)
	{
		foreach (var swap in swaps)
		{
			_ = deps.Discard(swap); // the change is made, so this can't fail it, and the next one tries again
		}

		return TellBindAsync(saved, deps, ct);
	}

	private static async Task<Maybe<Failure>> TellBindAsync(Saved saved, PublishDeps deps, CancellationToken ct)
	{
		if (saved.NewConf && await deps.Reconfig(ct) is Failure notConfigured)
		{
			return notConfigured;
		}

		// one zone that can't be reloaded must not hold up the others
		Maybe<Failure> first = M.None;
		foreach (var zone in saved.ToFinish)
		{
			var finished = await FinishAsync(zone, saved.Removed, deps, ct);
			first = first.OrElse(() => finished.FailureOrNone());
		}

		// reconfig alone notifies nobody, so a provider whose address was wrong would stay out of date (#136)
		foreach (var zone in saved.ToReconfigure)
		{
			var notified = await deps.Notify(zone, ct).BindAsync(_ => deps.ClearPending(zone, ct));
			first = first.OrElse(() => notified.FailureOrNone());
		}

		return first;
	}

	private static Failure UndoAll(Stack<Swap> swaps, PublishDeps deps, Failure failure)
	{
		foreach (var swap in swaps)
		{
			// the next sync puts this right, as the file no longer matches the database
			if (deps.Undo(swap) is Failure notUndone)
			{
				failure = R
					.Fail("{Error} {Path} could not be put back: {Reason}", $"{failure}", swap.Path, $"{notUndone}")
					.WithKind(FailureKind.Unexpected);
			}
		}

		return failure;
	}

	private static Task<Result<Saved>> SaveAsync(
		SqliteTransaction tx,
		PublishRequest request,
		PublishDeps deps,
		Stack<Swap> swaps,
		CancellationToken ct) =>
		request switch
		{
			AddZone add =>
				from zone in WithStoredProvidersAsync(tx, add.Zone with { Id = 0 }, deps, ct)
				from saved in PutAsync(tx, [(M.None, zone)], add.Reason, deps, swaps, ct)
				select saved,
			EditZone edit =>
				from old in ZoneStore.LoadAsync(tx, edit.ZoneId, ct)
				from edited in Edit(old, edit).AsTask()
				from zone in WithStoredProvidersAsync(tx, edited, deps, ct)
				from saved in PutAsync(tx, [(old, zone)], edit.Reason, deps, swaps, ct)
				select saved,
			RaiseSerial raise => // with no old version to compare, the zone is always published
				from zone in ZoneStore.LoadAsync(tx, raise.ZoneId, ct)
				from saved in zone.Serial == raise.Serial
					? PutAsync(tx, [(M.None, zone)], PublishReason.Heartbeat, deps, swaps, ct)
					: R.Wrap(new Saved([zone], [], Removed: false, NewConf: false, ToFinish: [], ToReconfigure: []))
						.AsTask()
				select saved,
			RemoveZone remove =>
				from zone in ZoneStore.LoadAsync(tx, remove.ZoneId, ct)
				from deleted in ZoneStore.DeleteAsync(tx, zone.Id, ct)
				from logged in ActivityStore.AddAsync(tx, new(deps.Now(), zone.Name, "Removed"), ct)
				from marked in PendingStore.MarkAsync(tx, zone.Name, ct)
				from newConf in PutConfAsync(tx, deps, swaps, ct)
				select new Saved([zone], [], Removed: true, newConf, ToFinish: [zone.Name], ToReconfigure: []),
			AddProvider add =>
				from stored in ProviderStore.SaveAsync(tx, add.Provider with { Id = 0 }, ct)
				select new Saved([], [], Removed: false, NewConf: false, ToFinish: [], ToReconfigure: []),
			EditProvider edit =>
				from old in ProviderStore.LoadAsync(tx, edit.ProviderId, ct)
				from provider in edit.Apply(old).AsTask()
				from all in ZoneStore.AllAsync(tx, ct) // loaded before the save, so they have the old details
				from stored in ProviderStore.SaveAsync(tx, provider with { Id = old.Id }, ct)
				from changed in Using(all, stored, deps).AsTask()
				from saved in PutAsync(tx, changed, PublishReason.Provider, deps, swaps, ct)
				select saved,
			DeleteProvider delete =>
				from provider in ProviderStore.LoadAsync(tx, delete.ProviderId, ct)
				from providers in ProviderStore.AllAsync(tx, ct)
				from all in ZoneStore.AllAsync(tx, ct)
				from allowed in CheckDeletion(provider, providers, all).AsTask()
				from saved in PutAsync(tx, Without(all, provider), PublishReason.Provider, deps, swaps, ct)
				from deleted in ProviderStore.DeleteAsync(tx, provider.Id, ct) // last, because the zones refer to it
				select saved,
		};

	/// <summary>
	/// Check that every zone would still have a nameserver to publish if one were deleted.
	/// </summary>
	/// <param name="provider">The provider to delete.</param>
	/// <param name="providers">Every provider.</param>
	/// <param name="zones">Every zone.</param>
	/// <returns>
	/// True, or a failure if it is the only provider, or the only one with a nameserver to publish of the zones
	/// that the failure names.
	/// </returns>
	internal static Result<bool> CheckDeletion(
		Provider provider,
		ImmutableArray<Provider> providers,
		ImmutableArray<Zone> zones)
	{
		if (providers.All(x => x.Id == provider.Id))
		{
			return R
				.Fail("{Provider} is the only provider, so it can't be deleted. Add another one first.", provider.Name)
				.WithKind(FailureKind.Invalid);
		}

		var stranded = zones
			.Where(zone => zone.Providers.Any(x => x.Provider.Id == provider.Id)
				&& !zone.Providers.Any(x => x.Provider.Id != provider.Id && x.Nameservers.Length > 0))
			.Select(x => ZonePages.Display(x.Name))
			.ToArray();
		return stranded.Length == 0
			? R.True
			: R.Fail(
				"{Provider} can't be deleted, because these zones have no other provider with a nameserver: " +
				"{Zones}. In the settings of each one, choose another provider and set it up, or tick a nameserver " +
				"of another that it has.",
				provider.Name,
				string.Join(", ", stranded))
				.WithKind(FailureKind.Invalid);
	}

	// each zone that uses the provider, as it was and without it
	private static ImmutableArray<(Maybe<Zone> Old, Zone New)> Without(ImmutableArray<Zone> zones, Provider provider) =>
		[
			.. zones
				.Where(zone => zone.Providers.Any(x => x.Provider.Id == provider.Id))
				.Select(zone => (
					M.Wrap(zone),
					zone with { Providers = zone.Providers.RemoveAll(x => x.Provider.Id == provider.Id) })),
		];

	// the stored serial, because a change may start from an old version of the zone
	private static Result<Zone> Edit(Zone old, EditZone edit) =>
		edit.Apply(old)
			.Filter(
				zone => zone.Id == old.Id && zone.Name == old.Name,
				_ => R.Fail("A zone can't be renamed. Add a new one instead.").WithKind(FailureKind.Invalid))
			.Map(zone => zone with { Serial = old.Serial });

	// a provider may have changed since whoever asked for this loaded it, and its details go into the files
	private static Task<Result<Zone>> WithStoredProvidersAsync(
		SqliteTransaction tx,
		Zone zone,
		PublishDeps deps,
		CancellationToken ct)
	{
		return
			from providers in zone.Providers.Select(WithStoredAsync).CollectAsync()
			select zone with { Providers = [.. providers] };

		Task<Result<ZoneProvider>> WithStoredAsync(ZoneProvider chosen) =>
			from provider in ProviderStore.LoadAsync(tx, chosen.Provider.Id, ct)
			from updated in WithProvider(chosen, provider, zone.Name, deps).AsTask()
			select updated;
	}

	// a provider that has just been chosen, or that didn't support TSIG until now, has no key yet
	private static Result<ZoneProvider> WithProvider(
		ZoneProvider chosen,
		Provider provider,
		DomainName zone,
		PublishDeps deps) =>
		(!provider.SupportsTsig ? TsigKey.NotMade
			: chosen.Key == TsigKey.NotMade ? deps.MakeKey(provider.Kind, zone)
			: chosen.Key)
		.Map(key => chosen with { Provider = provider, Key = key });

	// each zone that uses the provider, as it was and with the provider's new details
	private static Result<ImmutableArray<(Maybe<Zone> Old, Zone New)>> Using(
		ImmutableArray<Zone> zones,
		Provider provider,
		PublishDeps deps) =>
		zones
			.Where(zone => zone.Providers.Any(x => x.Provider.Id == provider.Id))
			.Select(zone => zone.Providers
				.Select(x => x.Provider.Id == provider.Id ? WithProvider(x, provider, zone.Name, deps) : x)
				.Collect()
				.Map(providers => (Old: M.Wrap(zone), New: zone with { Providers = [.. providers] })))
			.Collect()
			.Map(x => x.ToImmutableArray());

	// every zone is saved before any file is touched, so only the commit can fail once the files are in place
	private static Task<Result<Saved>> PutAsync(
		SqliteTransaction tx,
		ImmutableArray<(Maybe<Zone> Old, Zone New)> zones,
		string reason,
		PublishDeps deps,
		Stack<Swap> swaps,
		CancellationToken ct) =>
		from saved in zones.Select(x => SaveZoneAsync(tx, x.Old, x.New, reason, deps, ct)).CollectAsync()
		let files = saved.FilterMap(x => x.Text.Map(text => (x.Zone.Name, Text: text))).ToImmutableArray()
		from put in files.Select(x => deps.PutZone(x.Name, x.Text, ct).InspectAsync(swaps.Push)).CollectAsync()
		from newConf in zones.IsEmpty // a provider that no zone uses is not in zones.conf
			? R.False.AsTask()
			: PutConfAsync(tx, deps, swaps, ct)
		from toReconfigure in newConf
			? MarkNewAsync(tx, zones.Select(x => x.New.Name), ct)
			: R.Wrap(ImmutableArray<DomainName>.Empty).AsTask()
		select new Saved(
			[.. saved.Select(x => x.Zone)],
			[.. saved.SelectMany(x => x.Warnings)],
			Removed: false,
			newConf,
			ToFinish: [.. files.Select(x => x.Name)],
			toReconfigure);

	// if BIND can't read zones.conf now, the pending list is all that makes the next sync try again. Those that are on it
	// already have a file for BIND to read, so they must stay there after that
	private static Task<Result<ImmutableArray<DomainName>>> MarkNewAsync(
		SqliteTransaction tx,
		IEnumerable<DomainName> zones,
		CancellationToken ct) =>
		from pending in PendingStore.AllAsync(tx, ct)
		let added = zones.Except(pending).ToImmutableArray()
		from marked in added.Select(x => PendingStore.MarkAsync(tx, x, ct)).CollectAsync()
		select added;

	// the text is that of the new zone file, or None if the zone doesn't have to be published
	private static Task<Result<(Zone Zone, Maybe<string> Text, ImmutableArray<Problem> Warnings)>> SaveZoneAsync(
		SqliteTransaction tx,
		Maybe<Zone> old,
		Zone zone,
		string reason,
		PublishDeps deps,
		CancellationToken ct)
	{
		var validation = ZoneRules.Validate(zone);
		if (!validation.Errors.IsEmpty)
		{
			return Invalid(zone, validation.Errors).AsTask<(Zone, Maybe<string>, ImmutableArray<Problem>)>();
		}

		var now = deps.Now();
		if (old.IsSomeAnd(x => !MustPublish(x, zone)))
		{
			return
				from saved in ZoneStore.SaveAsync(tx, zone, now, ct)
				from kept in reason == PublishReason.Restore // or the comments that it replaces would be lost (#136)
					? AddVersionAsync(tx, saved, ZoneFile.Render(saved), reason, now, ct)
					: SnapshotStore.SetLatestRecordsAsync(tx, saved, ct)
				select (saved, (Maybe<string>)M.None, validation.Warnings);
		}

		var next = zone with { Serial = Serial.Next(zone.Serial, DateOnly.FromDateTime(now.UtcDateTime)) };
		var text = ZoneFile.Render(next);

		return
			from saved in ZoneStore.SaveAsync(tx, next, now, ct)
			from added in AddVersionAsync(tx, saved, text, reason, now, ct)
			from marked in PendingStore.MarkAsync(tx, saved.Name, ct)
			select (saved, M.Wrap(text), validation.Warnings);
	}

	// every version is in the activity too, which keeps it once the zone has gone (#181)
	private static Task<Result<bool>> AddVersionAsync(
		SqliteTransaction tx,
		Zone saved,
		string text,
		string reason,
		DateTimeOffset now,
		CancellationToken ct) =>
		from snapshot in SnapshotStore.AddAsync(tx, saved, text, reason, now, ct)
		from logged in ActivityStore.AddAsync(tx, GetActivity.NewVersion(saved, reason, now), ct)
		select logged;

	// a needless serial makes every provider copy the zone again (#136). A new key is only in zones.conf, but without a
	// new serial, a provider that still has the old one would look up to date until the next change failed to reach it.
	// The provider is compared too, because all those that don't support TSIG have the same empty key
	private static bool MustPublish(Zone old, Zone zone) =>
		ZoneFile.Render(old) != ZoneFile.Render(zone)
		|| zone.Providers.Select(x => (x.Provider.Id, x.Key))
			.Except(old.Providers.Select(x => (x.Provider.Id, x.Key)))
			.Any();

	private static Task<Result<bool>> PutConfAsync(
		SqliteTransaction tx,
		PublishDeps deps,
		Stack<Swap> swaps,
		CancellationToken ct) =>
		from zones in ZoneStore.AllAsync(tx, ct)
		from current in deps.ConfIsCurrent(zones, ct)
		from put in current
			? R.False.AsTask()
			: deps.PutConf(zones, ct).InspectAsync(swaps.Push).MapAsync(_ => true)
		select put;

	private static Failure Invalid(Zone zone, ImmutableArray<Problem> errors) =>
		R.Fail("The zone {Zone} is not valid: {Problems}", zone.Name.Value, new Problems(errors))
			.WithKind(FailureKind.Invalid);
}

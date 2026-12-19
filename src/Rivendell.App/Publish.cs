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
/// Change a zone: its records, SOA, DNSSEC state or which providers serve it.
/// </summary>
/// <param name="ZoneId">The zone's ID.</param>
/// <param name="Apply">
/// Returns the zone with the change made, or a failure to change nothing. It is given the zone as it is when its turn
/// comes, so it must change that and not a copy loaded earlier. It can't change the name.
/// </param>
/// <param name="Reason">Why, one of <see cref="PublishReason"/>.</param>
public sealed record EditZone(long ZoneId, Func<Zone, Result<Zone>> Apply, string Reason) : PublishRequest;

/// <summary>
/// Remove a zone, with its history. Its delegation must have gone from the registrar first (design §4.5).
/// </summary>
/// <param name="ZoneId">The zone's ID.</param>
public sealed record RemoveZone(long ZoneId) : PublishRequest;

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
}

/// <summary>
/// A change that has been saved.
/// </summary>
/// <param name="Zone">The zone as saved, or as it was before it was removed.</param>
/// <param name="Warnings">Problems with it that don't block publishing.</param>
/// <param name="NotReloaded">
/// Why BIND has not been told yet, if it hasn't. The change is kept, and telling BIND is tried again later.
/// </param>
public sealed record Published(Zone Zone, ImmutableArray<Problem> Warnings, Maybe<Failure> NotReloaded);

/// <summary>
/// A change that is saved, before BIND is told.
/// </summary>
/// <param name="Zone">The zone as saved, or as it was before it was removed.</param>
/// <param name="Warnings">Problems with it that don't block publishing.</param>
/// <param name="Removed">Whether it was removed.</param>
/// <param name="NewConf">Whether <c>zones.conf</c> changed too.</param>
public sealed record Saved(Zone Zone, ImmutableArray<Problem> Warnings, bool Removed, bool NewConf);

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
/// <param name="RemoveFiles">Deletes the files of a removed zone.</param>
/// <param name="Reconfig">Makes BIND read <c>zones.conf</c>.</param>
/// <param name="Reload">Makes BIND read a zone's file.</param>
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
	Func<DomainName, Result<bool>> RemoveFiles,
	Func<CancellationToken, Task<Result<bool>>> Reconfig,
	Func<DomainName, CancellationToken, Task<Result<bool>>> Reload,
	Func<DateTimeOffset> Now);

/// <summary>
/// Makes one change and puts it in front of BIND (design §4.5). Only <see cref="Publisher"/> calls this, so that two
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

		return await deps.Save(tx => SaveAsync(tx, request, deps, swaps, ct), ct) switch
		{
			Ok<Saved>(var saved) => new Published(saved.Zone, saved.Warnings, await TellBindAsync(saved, deps, ct)),
			Failure failure => UndoAll(swaps, deps, failure),
		};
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

	private static async Task<Maybe<Failure>> TellBindAsync(Saved saved, PublishDeps deps, CancellationToken ct)
	{
		var told =
			from configured in saved.NewConf ? deps.Reconfig(ct) : R.True.AsTask()
			from finished in FinishAsync(saved.Zone.Name, saved.Removed, deps, ct)
			select finished;

		return await told is Failure failure ? failure : M.None;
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
			AddZone add => PutAsync(tx, add.Zone with { Id = 0 }, add.Reason, deps, swaps, ct),
			EditZone edit =>
				from old in ZoneStore.LoadAsync(tx, edit.ZoneId, ct)
				from zone in Edit(old, edit).AsTask()
				from saved in PutAsync(tx, zone, edit.Reason, deps, swaps, ct)
				select saved,
			RemoveZone remove =>
				from zone in ZoneStore.LoadAsync(tx, remove.ZoneId, ct)
				from deleted in ZoneStore.DeleteAsync(tx, zone.Id, ct)
				from marked in PendingStore.MarkAsync(tx, zone.Name, ct)
				from newConf in PutConfAsync(tx, deps, swaps, ct)
				select new Saved(zone, [], Removed: true, newConf),
		};

	// the stored serial, because a change may start from an old version of the zone
	private static Result<Zone> Edit(Zone old, EditZone edit) =>
		from zone in edit.Apply(old)
		from same in zone.Id == old.Id && zone.Name == old.Name
			? R.True
			: R.Fail("A zone can't be renamed. Add a new one instead.").WithKind(FailureKind.Invalid)
		select zone with { Serial = old.Serial };

	// everything is saved before any file is touched, so only the commit can fail once the files are in place
	private static Task<Result<Saved>> PutAsync(
		SqliteTransaction tx,
		Zone zone,
		string reason,
		PublishDeps deps,
		Stack<Swap> swaps,
		CancellationToken ct)
	{
		var validation = ZoneRules.Validate(zone);
		if (!validation.Errors.IsEmpty)
		{
			return Invalid(validation.Errors).AsTask<Saved>();
		}

		var now = deps.Now();
		var next = zone with { Serial = Serial.Next(zone.Serial, DateOnly.FromDateTime(now.UtcDateTime)) };
		var text = ZoneFile.Render(next);

		return
			from saved in ZoneStore.SaveAsync(tx, next, now, ct)
			from snapshot in SnapshotStore.AddAsync(tx, saved, text, reason, now, ct)
			from marked in PendingStore.MarkAsync(tx, saved.Name, ct)
			from swap in deps.PutZone(saved.Name, text, ct).InspectAsync(swaps.Push)
			from newConf in PutConfAsync(tx, deps, swaps, ct)
			select new Saved(saved, validation.Warnings, Removed: false, newConf);
	}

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

	private static Failure Invalid(ImmutableArray<Problem> errors) =>
		R.Fail("The zone is not valid: {Problems}", string.Join(" ", errors.Select(x => x.Message)))
			.WithKind(FailureKind.Invalid);
}

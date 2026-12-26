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
/// View model for a zone's history.
/// </summary>
/// <param name="Name">The zone's name, without its trailing dot.</param>
/// <param name="Versions">One page of the versions that have been published, newest first.</param>
/// <param name="Pager">The pages before and after this one.</param>
/// <param name="BackUrl">The zone's page.</param>
public sealed record HistoryPage(string Name, ImmutableArray<HistoryRow> Versions, Pager Pager, string BackUrl);

/// <summary>
/// One version of a zone.
/// </summary>
/// <param name="Serial">The serial.</param>
/// <param name="Time">When it was published, in UTC.</param>
/// <param name="Reason">Why, one of <see cref="PublishReason"/>.</param>
/// <param name="FileUrl">The zone file that was published.</param>
/// <param name="RestoreUrl">The form that restores it, or <c>None</c> if it is the current version.</param>
/// <param name="ChangesUrl">What changed since the version before it, or <c>None</c> if it is the first.</param>
public sealed record HistoryRow(
	string Serial,
	string Time,
	string Reason,
	string FileUrl,
	Maybe<string> RestoreUrl,
	Maybe<string> ChangesUrl);

/// <summary>
/// View model for what differs between two versions of a zone.
/// </summary>
/// <param name="Title">Which versions they are.</param>
/// <param name="Lines">The lines that differ: those that were removed, then those that were added.</param>
/// <param name="BackUrl">The zone's history.</param>
public sealed record ChangesPage(string Title, ImmutableArray<ChangeLine> Lines, string BackUrl);

/// <summary>
/// One line that differs between two versions.
/// </summary>
/// <param name="Sign">Either <c>-</c> or <c>+</c>.</param>
/// <param name="Meaning">What the sign means, for those who can't see it or don't know it.</param>
/// <param name="Css">The class that colours it.</param>
/// <param name="Text">The line.</param>
public sealed record ChangeLine(string Sign, string Meaning, string Css, string Text);

/// <summary>
/// The pages that show a zone's earlier versions and restore one.
/// </summary>
public static class HistoryPages
{
	/// <summary>
	/// Return one page of a zone's history.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="page">Which page, from 1. Anything less is the first.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The view model, or a failure if there is no such zone or it can't be read.</returns>
	public static Task<Result<HistoryPage>> ViewAsync(long zoneId, int page, EditorDeps deps, CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from history in deps.History(zoneId, ct)
		let skip = (int)Math.Min(Pager.Skip(page), history.Length)
		select new HistoryPage(
			ZonePages.Display(zone.Name),
			[
				// the newest is the current one. Another can have the same serial, if restoring it changed only comments
				.. history.Index().Skip(skip).Take(Pager.Size).Select(row => ToRow(zoneId, history, row.Index)),
			],
			Pager.For(Links.Zone(zoneId, "/history"), page, history.Length - skip > Pager.Size),
			Links.Zone(zoneId));

	private static HistoryRow ToRow(long zoneId, ImmutableArray<Snapshot> history, int i) =>
		new(
			Form.Text(history[i].Serial),
			Time(history[i]),
			history[i].Reason,
			Links.Snapshot(zoneId, history[i].Id),
			i == 0 ? M.None : Links.Snapshot(zoneId, history[i].Id, "/restore"),
			i + 1 < history.Length ? Links.Changes(zoneId, history[i + 1].Id, history[i].Id) : M.None);

	/// <summary>
	/// Return the zone file that a snapshot published.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="snapshotId">The snapshot's ID.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The view model, or a failure if the zone has no such snapshot or it can't be read.</returns>
	public static Task<Result<ZoneTextModel>> FileAsync(
		long zoneId,
		long snapshotId,
		EditorDeps deps,
		CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from content in deps.Snapshot(zoneId, snapshotId, ct)
		select new ZoneTextModel(
			$"Zone file for {ZonePages.Display(zone.Name)}, published {Time(content.Snapshot)}",
			content.ZoneText,
			M.None,
			Links.Zone(zoneId, "/history"));

	/// <summary>
	/// Return what differs between two snapshots of a zone.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="fromId">The ID of the snapshot to start from.</param>
	/// <param name="toId">The ID of the snapshot to compare with it.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The view model, or a failure if the zone doesn't have both snapshots or one can't be read.</returns>
	public static Task<Result<ChangesPage>> ChangesAsync(
		long zoneId,
		long fromId,
		long toId,
		EditorDeps deps,
		CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from before in deps.Snapshot(zoneId, fromId, ct)
		from after in deps.Snapshot(zoneId, toId, ct)
		let changes = ZoneDiff.Compare((before.ZoneText, before.Records), (after.ZoneText, after.Records))
		select new ChangesPage(
			$"Changes to {ZonePages.Display(zone.Name)} from {Version(before.Snapshot)} to {Version(after.Snapshot)}",
			[
				.. changes.Removed.Select(x => new ChangeLine("-", "removed", "text-red", x)),
				.. changes.Added.Select(x => new ChangeLine("+", "added", "text-green", x)),
			],
			Links.Zone(zoneId, "/history"));

	/// <summary>
	/// Return the form that asks before restoring a snapshot.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="snapshotId">The snapshot's ID.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The form, or a failure if the zone has no such snapshot or it can't be read.</returns>
	public static Task<Result<FormModel>> RestorationAsync(
		long zoneId,
		long snapshotId,
		EditorDeps deps,
		CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from content in deps.Snapshot(zoneId, snapshotId, ct)
		from history in deps.History(zoneId, ct)
		select RestoreForm(zone, content.Snapshot) with
		{
			// the newest is the current one. It shows more than restoring changes, which the warning says
			More = history.FirstOrNone().Map(x => new FormLink(
				"Compare with the current version",
				Links.Changes(zoneId, x.Id, snapshotId))),
		};

	/// <summary>
	/// Replace a zone's records with those of a snapshot, and publish it with a new serial if that changes its file.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="snapshotId">The snapshot's ID.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The zone's page to go to, or the form again if the records were refused, or a failure if the zone has no such
	/// snapshot or it can't be read.
	/// </returns>
	public static Task<Result<Submitted<FormModel>>> RestoreAsync(
		long zoneId,
		long snapshotId,
		EditorDeps deps,
		CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from content in deps.Snapshot(zoneId, snapshotId, ct)
		from submitted in ZoneForms.SubmitAsync(
			deps.Publish(new EditZone(zoneId, x => x with { Records = content.Records }, PublishReason.Restore))
				.MapFailureAsync(x => NameRecords(x, content.Records))
				.MapAsync(_ => Links.Zone(zoneId)),
			RestoreForm(zone, content.Snapshot))
		select submitted;

	private static FormModel RestoreForm(Zone zone, Snapshot snapshot) =>
		new(
			$"Restore {ZonePages.Display(zone.Name)} to serial {Form.Text(snapshot.Serial)}",
			Links.Snapshot(zone.Id, snapshot.Id, "/restore"),
			"Restore",
			Links.Zone(zone.Id, "/history"),
			Fields: [])
		{
			Warnings =
			[
				$"This replaces all the zone's records with those published {Time(snapshot)}. Only the records come " +
				"back: the SOA settings, default TTL and providers stay as they are now, even where the comparison " +
				"shows that they differ. The serial goes up only if that changes the zone file. The current " +
				"version stays in the history.",
			],
		};

	// the form doesn't show the records, so each problem has to say which one it is about
	private static Failure NameRecords(Failure failure, ImmutableArray<Record> records) =>
		failure.WithMessage(
			"{Problems}",
			new Problems([.. Problems.In(failure).Select(x => x with { Message = Owner(x, records) + x.Message })]));

	private static string Owner(Problem problem, ImmutableArray<Record> records) =>
		problem.RecordId
			.Bind(id => records.FirstOrNone(x => x.Id == id))
			.Map(x => $"{x.Name} {RDataText.TypeOf(x.Data)} {RDataText.Render(x.Data)}: ")
			.UnwrapOr(string.Empty);

	private static string Version(Snapshot snapshot) =>
		$"serial {Form.Text(snapshot.Serial)} ({Time(snapshot)})";

	private static string Time(Snapshot snapshot) =>
		snapshot.CreatedAt.ToString("u", F.DisplayCulture);
}

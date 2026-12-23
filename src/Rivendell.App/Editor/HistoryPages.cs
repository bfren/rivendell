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
/// <param name="Versions">Every version that has been published, newest first.</param>
/// <param name="BackUrl">The zone's page.</param>
public sealed record HistoryPage(string Name, ImmutableArray<HistoryRow> Versions, string BackUrl);

/// <summary>
/// One version of a zone.
/// </summary>
/// <param name="Serial">The serial.</param>
/// <param name="Time">When it was published, in UTC.</param>
/// <param name="Reason">Why, one of <see cref="PublishReason"/>.</param>
/// <param name="FileUrl">The zone file that was published.</param>
/// <param name="RestoreUrl">The form that restores it, or <c>None</c> if it is the current version.</param>
public sealed record HistoryRow(string Serial, string Time, string Reason, string FileUrl, Maybe<string> RestoreUrl);

/// <summary>
/// The pages that show a zone's earlier versions and restore one.
/// </summary>
public static class HistoryPages
{
	/// <summary>
	/// Return a zone's history.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The view model, or a failure if there is no such zone or it can't be read.</returns>
	public static Task<Result<HistoryPage>> ViewAsync(long zoneId, EditorDeps deps, CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from history in deps.History(zoneId, ct)
		select new HistoryPage(
			ZonePages.Display(zone.Name),
			[
				// the newest is the current one. Another can have the same serial, if restoring it changed only comments
				.. history.Select((x, i) => new HistoryRow(
					Form.Text(x.Serial),
					Time(x),
					x.Reason,
					Links.Snapshot(zoneId, x.Id),
					i == 0 ? M.None : Links.Snapshot(zoneId, x.Id, "/restore"))),
			],
			Links.Zone(zoneId));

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
		select RestoreForm(zone, content.Snapshot);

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
			Warning =
				$"This replaces all the zone's records with those published {Time(snapshot)}. Only the records come " +
				"back: the SOA settings, default TTL and providers stay as they are now. The serial goes " +
				"up only if that changes the zone file. The current version stays in the history.",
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

	private static string Time(Snapshot snapshot) =>
		snapshot.CreatedAt.ToString("u", F.DisplayCulture);
}

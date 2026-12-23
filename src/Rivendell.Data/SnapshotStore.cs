// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.Data;

/// <summary>
/// One entry in a zone's history.
/// </summary>
/// <param name="Id">The database ID.</param>
/// <param name="ZoneId">The zone's ID.</param>
/// <param name="Serial">The serial that was published.</param>
/// <param name="CreatedAt">When it was published.</param>
/// <param name="Reason">What caused it, such as <c>edit</c>, <c>ddns</c>, <c>restore</c> or <c>import</c>.</param>
public sealed record Snapshot(long Id, long ZoneId, uint Serial, DateTimeOffset CreatedAt, string Reason);

/// <summary>
/// What a zone held when a snapshot was taken.
/// </summary>
/// <param name="Snapshot">The snapshot.</param>
/// <param name="Records">
/// The records, each with its own negative ID. Their old IDs may be gone, so restoring them adds new records.
/// </param>
/// <param name="ZoneText">The zone file that was published.</param>
public sealed record SnapshotContent(Snapshot Snapshot, ImmutableArray<Record> Records, string ZoneText);

/// <summary>
/// Saving and loading snapshots, one for each successful publish.
/// </summary>
public static class SnapshotStore
{
	private const string Columns =
		"id, zone_id, serial, created_at, reason";

	/// <summary>
	/// Add a snapshot of a zone.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="zone">The zone as published. It must be saved already.</param>
	/// <param name="zoneText">The zone file that was published.</param>
	/// <param name="reason">What caused it, such as <c>edit</c>.</param>
	/// <param name="now">The time.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The snapshot, or a failure if the zone is not in the database.</returns>
	public static Task<Result<Snapshot>> AddAsync(
		SqliteTransaction tx,
		Zone zone,
		string zoneText,
		string reason,
		DateTimeOffset now,
		CancellationToken ct) =>
		R.TryAsync(async () =>
		{
			var id = await tx.ScalarAsync(
				"""
				INSERT INTO snapshot (zone_id, serial, created_at, reason, records_json, zone_text)
				VALUES ($zone_id, $serial, $created_at, $reason, $records_json, $zone_text)
				RETURNING id
				""",
				ct,
				("$zone_id", zone.Id),
				("$serial", zone.Serial),
				("$created_at", Sql.FormatTime(now)),
				("$reason", reason),
				("$records_json", ToJson(zone.Records)),
				("$zone_text", zoneText));
			return new Snapshot(id, zone.Id, zone.Serial, now.ToUniversalTime(), reason);
		});

	/// <summary>
	/// Replace the records in a zone's latest snapshot, after a change that isn't in its zone file, such as to a comment.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="zone">The zone as saved.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>True, even if the zone has no snapshot, or a failure if it can't be saved.</returns>
	public static Task<Result<bool>> SetLatestRecordsAsync(SqliteTransaction tx, Zone zone, CancellationToken ct) =>
		R.TryAsync(async () =>
		{
			await tx.ExecuteAsync(
				"""
				UPDATE snapshot SET records_json = $records_json
				WHERE id = (SELECT MAX(id) FROM snapshot WHERE zone_id = $zone_id)
				""",
				ct,
				("$zone_id", zone.Id),
				("$records_json", ToJson(zone.Records)));
			return true;
		});

	/// <summary>
	/// List a zone's snapshots, newest first.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The snapshots, with none for a zone that doesn't exist, or a failure if any can't be read.</returns>
	public static Task<Result<ImmutableArray<Snapshot>>> ListAsync(
		SqliteTransaction tx,
		long zoneId,
		CancellationToken ct) =>
		Sql.TryAsync(() => tx.QueryAsync(
			$"SELECT {Columns} FROM snapshot WHERE zone_id = $zone_id ORDER BY id DESC",
			row => R.Wrap(Map(row)),
			ct,
			("$zone_id", zoneId)));

	/// <summary>
	/// Load what a snapshot holds, to view or restore it.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="zoneId">The zone's ID, so that one zone can't be given another's records.</param>
	/// <param name="id">The snapshot's ID.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The snapshot, its records and its zone file, or a failure if the zone has no such snapshot or it can't be read.
	/// </returns>
	public static Task<Result<SnapshotContent>> LoadAsync(
		SqliteTransaction tx,
		long zoneId,
		long id,
		CancellationToken ct) =>
		Sql.TryAsync(() => tx
			.QueryAsync(
				$"SELECT {Columns}, records_json, zone_text FROM snapshot WHERE id = $id AND zone_id = $zone_id",
				row =>
					from records in FromJson(row.GetString(5))
					select new SnapshotContent(Map(row), records, row.GetString(6)),
				ct,
				("$id", id),
				("$zone_id", zoneId))
			.BindAsync(found => found.SingleOrNone().ToResult(() => R
				.Fail("There is no snapshot with ID {Id}", id)
				.WithKind(FailureKind.NotFound))));

	private static Snapshot Map(SqliteDataReader row) =>
		new(
			Id: row.GetInt64(0),
			ZoneId: row.GetInt64(1),
			Serial: row.GetUInt32(2),
			CreatedAt: Sql.ParseTime(row.GetString(3)),
			Reason: row.GetString(4));

	private static string ToJson(ImmutableArray<Record> records) =>
		JsonSerializer.Serialize([.. records.Select(RecordRow.From)], Json.Default.RecordRowArray);

	private static Result<ImmutableArray<Record>> FromJson(string json) =>
		Json.Parse(json, Json.Default.RecordRowArray)
			.Bind(rows => rows.Select((row, i) => row.ToRecord(-1 - i)).Collect())
			.Map(records => records.ToImmutableArray());
}

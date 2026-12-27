// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.Data;

/// <summary>
/// Loading and saving zones, with their providers and records.
/// </summary>
/// <remarks>
/// Everything read is parsed by the domain, so a row that is not valid gives a failure, never part of a zone.
/// </remarks>
public static class ZoneStore
{
	private const string Columns =
		"id, name, serial, default_ttl, soa_rname, soa_refresh, soa_retry, soa_expire, soa_minimum, dnssec";

	/// <summary>
	/// Load every zone, in order of name.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The zones, or a failure if any of them can't be read.</returns>
	public static Task<Result<ImmutableArray<Zone>>> AllAsync(SqliteTransaction tx, CancellationToken ct) =>
		Sql.TryAsync(() => tx
			.QueryAsync($"SELECT {Columns} FROM zone ORDER BY name", Map, ct)
			.BindAsync(zones => zones.Select(x => FillAsync(tx, x, ct)).CollectAsync())
			.MapAsync(zones => zones.ToImmutableArray()));

	/// <summary>
	/// Load one zone.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="id">The zone's ID.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The zone, or a failure if there is no zone with that ID or it can't be read.</returns>
	public static Task<Result<Zone>> LoadAsync(SqliteTransaction tx, long id, CancellationToken ct) =>
		Sql.TryAsync(() => tx
			.QueryAsync($"SELECT {Columns} FROM zone WHERE id = $id", Map, ct, ("$id", id))
			.BindAsync(found => found.SingleOrNone().ToResult(() => NotFound(id)))
			.BindAsync(zone => FillAsync(tx, zone, ct)));

	/// <summary>
	/// Add a zone, or change one. Its records and providers are replaced by those given.
	/// </summary>
	/// <remarks>
	/// To change a zone, load it in the same <see cref="Db.WriteAsync"/> transaction, apply the change and save it.
	/// Saving a copy loaded earlier would undo what others have saved since.
	/// </remarks>
	/// <param name="tx">The transaction. Roll it back after a failure, which can leave the zone half saved.</param>
	/// <param name="zone">
	/// The zone. With an ID of 0 or less, it is added. So is each record with an ID of 0 or less: the others keep
	/// their IDs. Its providers must be saved already.
	/// </param>
	/// <param name="now">The time, to store with the zone.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The zone with the database IDs of it and its records, or a failure if its name is in use, there is no zone with
	/// its ID, it has two identical records or a record's ID is not one that the zone has now.
	/// </returns>
	public static Task<Result<Zone>> SaveAsync(
		SqliteTransaction tx,
		Zone zone,
		DateTimeOffset now,
		CancellationToken ct) =>
		Sql.TryAsync(() =>
			from id in SaveZoneAsync(tx, zone, now, ct)
			from saved in ReplaceProvidersAsync(tx, id, zone.Providers, ct)
			from oldIds in DeleteRecordsAsync(tx, id, ct)
			from records in InsertRecordsAsync(tx, id, oldIds, zone.Records, ct)
			select zone with { Id = id, Records = records });

	/// <summary>
	/// Delete a zone, with its records and snapshots.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="id">The zone's ID.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>True, or a failure if there is no zone with that ID.</returns>
	public static Task<Result<bool>> DeleteAsync(SqliteTransaction tx, long id, CancellationToken ct) =>
		Sql.TryAsync(async () =>
			await tx.ExecuteAsync("DELETE FROM zone WHERE id = $id", ct, ("$id", id)) == 1
				? R.True
				: NotFound(id));

	/// <summary>
	/// Add the secret of a key to every zone that uses it and has none. Those made before Rivendell kept secrets are
	/// only in files (#69).
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="name">The key's name, in any case.</param>
	/// <param name="secret">The secret.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>How many it was added to, or a failure if the database can't be changed.</returns>
	public static Task<Result<int>> AddSecretAsync(
		SqliteTransaction tx,
		string name,
		string secret,
		CancellationToken ct) =>
		Sql.TryAsync(async () => R.Wrap(await tx.ExecuteAsync(
			"""
			UPDATE zone_provider SET tsig_secret = $secret
			WHERE tsig_secret IS NULL AND tsig_key = $name COLLATE NOCASE
			""",
			ct,
			("$name", name),
			("$secret", secret))));

	private static async Task<Result<long>> SaveZoneAsync(
		SqliteTransaction tx,
		Zone zone,
		DateTimeOffset now,
		CancellationToken ct)
	{
		(string, object?)[] values =
		[
			("$id", zone.Id),
			("$name", zone.Name.Value),
			("$serial", zone.Serial),
			("$default_ttl", zone.DefaultTtl),
			("$soa_rname", zone.Soa.Rname.Value),
			("$soa_refresh", zone.Soa.Refresh),
			("$soa_retry", zone.Soa.Retry),
			("$soa_expire", zone.Soa.Expire),
			("$soa_minimum", zone.Soa.Minimum),
			("$dnssec", ToText(zone.Dnssec)),
			("$now", Sql.FormatTime(now)),
		];

		if (zone.Id <= 0)
		{
			return await tx.ScalarAsync(
				"""
				INSERT INTO zone (name, serial, default_ttl, soa_rname, soa_refresh, soa_retry, soa_expire, soa_minimum,
				                  dnssec, created_at, updated_at)
				VALUES ($name, $serial, $default_ttl, $soa_rname, $soa_refresh, $soa_retry, $soa_expire, $soa_minimum,
				        $dnssec, $now, $now)
				RETURNING id
				""",
				ct,
				values);
		}

		var changed = await tx.ExecuteAsync(
			"""
			UPDATE zone
			SET name = $name, serial = $serial, default_ttl = $default_ttl, soa_rname = $soa_rname,
			    soa_refresh = $soa_refresh, soa_retry = $soa_retry, soa_expire = $soa_expire,
			    soa_minimum = $soa_minimum, dnssec = $dnssec, updated_at = $now
			WHERE id = $id
			""",
			ct,
			values);
		return changed == 1 ? zone.Id : NotFound(zone.Id);
	}

	private static async Task<Result<bool>> ReplaceProvidersAsync(
		SqliteTransaction tx,
		long zoneId,
		ImmutableArray<ZoneProvider> providers,
		CancellationToken ct)
	{
		await tx.ExecuteAsync("DELETE FROM zone_provider WHERE zone_id = $zone_id", ct, ("$zone_id", zoneId));
		foreach (var (position, chosen) in providers.Index())
		{
			await tx.ExecuteAsync(
				"""
				INSERT INTO zone_provider (zone_id, provider_id, position, tsig_key, tsig_secret, omitted_ns)
				VALUES ($zone_id, $provider_id, $position, $tsig_key, $tsig_secret, $omitted_ns)
				""",
				ct,
				("$zone_id", zoneId),
				("$provider_id", chosen.Provider.Id),
				("$position", position),
				("$tsig_key", chosen.Key.Name),
				("$tsig_secret", chosen.Key.Secret.OrNull()),
				("$omitted_ns", ProviderStore.ToJson(chosen.Omitted)));
		}

		return R.True;
	}

	// not an UPDATE for each record: two records that swap their data would break the unique constraint half way
	private static Task<Result<ImmutableArray<long>>> DeleteRecordsAsync(
		SqliteTransaction tx,
		long zoneId,
		CancellationToken ct) =>
		tx.QueryAsync(
			"DELETE FROM record WHERE zone_id = $zone_id RETURNING id",
			row => R.Wrap(row.GetInt64(0)),
			ct,
			("$zone_id", zoneId));

	private static async Task<Result<ImmutableArray<Record>>> InsertRecordsAsync(
		SqliteTransaction tx,
		long zoneId,
		ImmutableArray<long> oldIds,
		ImmutableArray<Record> records,
		CancellationToken ct)
	{
		// an ID that the zone no longer has is from an out-of-date copy: saving it would bring back a deleted record
		if (records.Any(x => x.Id > 0 && !oldIds.Contains(x.Id)))
		{
			return R.Fail("The zone has changed since it was loaded").WithKind(FailureKind.Conflict);
		}

		var saved = ImmutableArray.CreateBuilder<Record>(records.Length);
		foreach (var record in records)
		{
			var row = RecordRow.From(record);
			var id = await tx.ScalarAsync(
				"""
				INSERT INTO record (id, zone_id, name, type, ttl, rdata, ddns, comment)
				VALUES ($id, $zone_id, $name, $type, $ttl, $rdata, $ddns, $comment)
				RETURNING id
				""",
				ct,
				("$id", record.Id > 0 ? record.Id : null), // null: SQLite gives it a new ID
				("$zone_id", zoneId),
				("$name", row.Name),
				("$type", row.Type),
				("$ttl", row.Ttl),
				("$rdata", row.Data),
				("$ddns", row.Ddns),
				("$comment", row.Comment));
			saved.Add(record with { Id = id });
		}

		return saved.ToImmutable();
	}

	private static Task<Result<Zone>> FillAsync(SqliteTransaction tx, Zone zone, CancellationToken ct) =>
		from providers in ProviderStore.ForZoneAsync(tx, zone.Id, ct)
		from records in tx.QueryAsync(
			"SELECT id, name, ttl, type, rdata, ddns, comment FROM record WHERE zone_id = $zone_id ORDER BY id",
			MapRecord,
			ct,
			("$zone_id", zone.Id))
		select zone with { Providers = providers, Records = records };

	private static Result<Record> MapRecord(SqliteDataReader row) =>
		new RecordRow(
			Name: row.GetString(1),
			Ttl: row.GetUInt32(2),
			Type: row.GetString(3),
			Data: row.GetString(4),
			Ddns: row.GetText(5),
			Comment: row.GetText(6))
			.ToRecord(row.GetInt64(0));

	// the providers and records are empty until FillAsync adds them
	private static Result<Zone> Map(SqliteDataReader row) =>
		from name in DomainName.Parse(row.GetString(1))
		from rname in DomainName.Parse(row.GetString(4))
		from dnssec in ParseDnssec(row.GetString(9))
		select new Zone(
			Id: row.GetInt64(0),
			Name: name,
			Serial: row.GetUInt32(2),
			DefaultTtl: row.GetUInt32(3),
			Soa: new(rname, row.GetUInt32(5), row.GetUInt32(6), row.GetUInt32(7), row.GetUInt32(8)),
			Dnssec: dnssec,
			Providers: [],
			Records: []);

	// written out, not ToString(), so renaming a state in code can't change what the database holds
	private static string ToText(DnssecState state) =>
		state switch
		{
			DnssecState.Off => "off",
			DnssecState.Signing => "signing",
			DnssecState.AwaitingDs => "awaiting-ds",
			DnssecState.Secure => "secure",
			DnssecState.Unsigning => "unsigning",
			_ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown DNSSEC state."),
		};

	private static Result<DnssecState> ParseDnssec(string text) =>
		text switch
		{
			"off" => DnssecState.Off,
			"signing" => DnssecState.Signing,
			"awaiting-ds" => DnssecState.AwaitingDs,
			"secure" => DnssecState.Secure,
			"unsigning" => DnssecState.Unsigning,
			_ => R.Fail("'{State}' is not a DNSSEC state", text),
		};

	private static Failure NotFound(long id) =>
		R.Fail("There is no zone with ID {Id}", id).WithKind(FailureKind.NotFound);
}

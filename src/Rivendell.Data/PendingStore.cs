// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Rivendell.Domain;
using Wrap;

namespace Rivendell.Data;

/// <summary>
/// The zones with a saved change that BIND has not been told about yet.
/// </summary>
public static class PendingStore
{
	/// <summary>
	/// List them, in order of name.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The zone names, some of which may be of removed zones, or a failure if any can't be read.</returns>
	public static Task<Result<ImmutableArray<DomainName>>> AllAsync(SqliteTransaction tx, CancellationToken ct) =>
		Sql.TryAsync(() => tx.QueryAsync(
			"SELECT zone_name FROM pending_reload ORDER BY zone_name",
			row => DomainName.Parse(row.GetString(0)),
			ct));

	/// <summary>
	/// Add a zone, if it is not there already. Do this in the transaction that saves the change, so that a crash
	/// before BIND is told can't lose it.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="zone">The zone name.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>True, or a failure if it can't be saved.</returns>
	public static Task<Result<bool>> MarkAsync(SqliteTransaction tx, DomainName zone, CancellationToken ct) =>
		ExecuteAsync(tx, "INSERT INTO pending_reload (zone_name) VALUES ($name) ON CONFLICT DO NOTHING", zone, ct);

	/// <summary>
	/// Take a zone out, once BIND has been told.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="zone">The zone name.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>True, even if it was not there, or a failure if it can't be saved.</returns>
	public static Task<Result<bool>> ClearAsync(SqliteTransaction tx, DomainName zone, CancellationToken ct) =>
		ExecuteAsync(tx, "DELETE FROM pending_reload WHERE zone_name = $name", zone, ct);

	private static Task<Result<bool>> ExecuteAsync(
		SqliteTransaction tx,
		string sql,
		DomainName zone,
		CancellationToken ct) =>
		R.TryAsync(async () =>
		{
			await tx.ExecuteAsync(sql, ct, ("$name", zone.Value));
			return true;
		});
}

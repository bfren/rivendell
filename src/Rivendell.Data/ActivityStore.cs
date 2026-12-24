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
/// Something that happened.
/// </summary>
/// <param name="At">When it happened.</param>
/// <param name="Zone">The zone it happened to, or <c>None</c> if it is about every zone.</param>
/// <param name="What">What happened, for people to read.</param>
public sealed record ActivityEntry(DateTimeOffset At, Maybe<DomainName> Zone, string What);

/// <summary>
/// Saving and loading what happened across all zones. A zone is held by name, so its entries outlive it.
/// </summary>
public static class ActivityStore
{
	/// <summary>
	/// Add an entry.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="entry">The entry.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>True, or a failure if it can't be saved.</returns>
	public static Task<Result<bool>> AddAsync(SqliteTransaction tx, ActivityEntry entry, CancellationToken ct) =>
		R.TryAsync(async () =>
		{
			await tx.ExecuteAsync(
				"INSERT INTO activity (at, zone_name, what) VALUES ($at, $zone_name, $what)",
				ct,
				("$at", Sql.FormatTime(entry.At)),
				("$zone_name", entry.Zone.Map(x => (object)x.Value).UnwrapOr(DBNull.Value)),
				("$what", entry.What));
			return true;
		});

	/// <summary>
	/// List the latest entries, newest first.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="skip">How many of the newest to leave out.</param>
	/// <param name="count">How many to return at most.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The entries, or a failure if any can't be read.</returns>
	public static Task<Result<ImmutableArray<ActivityEntry>>> LatestAsync(
		SqliteTransaction tx,
		long skip,
		int count,
		CancellationToken ct) =>
		Sql.TryAsync(() => tx.QueryAsync(
			"SELECT at, zone_name, what FROM activity ORDER BY id DESC LIMIT $count OFFSET $skip",
			row =>
				from zone in row.IsDBNull(1)
					? R.Wrap<Maybe<DomainName>>(M.None)
					: DomainName.Parse(row.GetString(1)).Map(x => M.Wrap(x))
				select new ActivityEntry(Sql.ParseTime(row.GetString(0)), zone, row.GetString(2)),
			ct,
			("$count", count),
			("$skip", skip)));
}

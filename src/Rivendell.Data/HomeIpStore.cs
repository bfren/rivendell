// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Globalization;
using System.Net;
using Microsoft.Data.Sqlite;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.Data;

/// <summary>
/// The last home address that was seen.
/// </summary>
/// <param name="Address">The address.</param>
/// <param name="At">When it was last seen.</param>
public sealed record HomeSeen(IPAddress Address, DateTimeOffset At);

/// <summary>
/// The last home address that was seen, and when, kept in the <c>setting</c> table so that a restart doesn't lose it.
/// </summary>
public static class HomeIpStore
{
	/// <summary>
	/// Return the last address that was seen, and when.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The address and time, or <c>None</c> if there is none or either is not valid, or a failure if they can't be read.
	/// </returns>
	public static Task<Result<Maybe<HomeSeen>>> LastAsync(SqliteTransaction tx, CancellationToken ct) =>
		Sql.TryAsync(async () =>
		{
			var last = await tx.QueryAsync(
				"""
				SELECT address.value, seen.value FROM setting address, setting seen
				WHERE address.key = 'home.ipv4' AND seen.key = 'home.ip.checked_at'
				""",
				row => R.Wrap((Address: row.GetString(0), At: row.GetString(1))),
				ct);
			return last.Map(x => x.FirstOrNone().Bind(y =>
				from address in M.Parse<IPAddress>(y.Address, CultureInfo.InvariantCulture)
				from at in M.Parse<DateTimeOffset>(y.At, CultureInfo.InvariantCulture)
				select new HomeSeen(address, at)));
		});

	/// <summary>
	/// Save the address that has just been seen in place of the last one.
	/// </summary>
	/// <param name="tx">The transaction.</param>
	/// <param name="address">The address.</param>
	/// <param name="now">When it was seen.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The last one, or <c>None</c> if there was none, or a failure if it can't be saved.</returns>
	public static Task<Result<Maybe<IPAddress>>> ReplaceAsync(
		SqliteTransaction tx,
		IPAddress address,
		DateTimeOffset now,
		CancellationToken ct) =>
		Sql.TryAsync(async () =>
		{
			var last = await LastAsync(tx, ct);
			await tx.ExecuteAsync(
				"""
				INSERT INTO setting (key, value) VALUES ('home.ipv4', $address), ('home.ip.checked_at', $now)
				ON CONFLICT (key) DO UPDATE SET value = excluded.value
				""",
				ct,
				("$address", address.ToString()),
				("$now", Sql.FormatTime(now)));

			return last.Map(x => x.Map(y => y.Address));
		});
}

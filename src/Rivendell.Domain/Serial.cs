// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Wrap;
using Wrap.Extensions;

namespace Rivendell.Domain;

/// <summary>
/// Zone serials in YYYYMMDDnn form.
/// </summary>
public static class Serial
{
	/// <summary>
	/// How long a zone can go without a new serial. With the usual expire time of 28 days, that leaves 3 weeks to act
	/// once a provider is found to have stopped.
	/// </summary>
	public static readonly TimeSpan MaxAge =
		TimeSpan.FromDays(7);

	/// <summary>
	/// The next serial after <paramref name="current"/>: today's first serial (YYYYMMDD00), or
	/// <paramref name="current"/> + 1 if that is higher. More than 99 changes in a day simply runs
	/// into the next day's range, which is harmless.
	/// </summary>
	public static uint Next(uint current, DateOnly today) =>
		Math.Max(FirstOf(today), current + 1);

	/// <summary>
	/// The first serial for <paramref name="day"/> (YYYYMMDD00).
	/// </summary>
	public static uint FirstOf(DateOnly day) =>
		(uint)((day.Year * 10_000) + (day.Month * 100) + day.Day) * 100;

	/// <summary>
	/// Return whether a zone has gone too long without a new serial. Until it has one, a provider that has stopped
	/// checking it looks the same as one with nothing to copy, and the zone expires there with no warning (#151).
	/// </summary>
	/// <param name="zone">The zone.</param>
	/// <param name="since">When its serial was first published, or <c>None</c> if nothing says.</param>
	/// <param name="now">The time.</param>
	/// <returns>True after <see cref="MaxAge"/>, or a quarter of the SOA expire time if that is less.</returns>
	public static bool IsStale(Zone zone, Maybe<DateTimeOffset> since, DateTimeOffset now) =>
		!since.IsSomeAnd(x => (now - x).TotalSeconds < Math.Min(MaxAge.TotalSeconds, zone.Soa.Expire / 4.0));
}

// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.Domain;

/// <summary>
/// Zone serials in YYYYMMDDnn form.
/// </summary>
public static class Serial
{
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
}

// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;

namespace Rivendell.Domain;

/// <summary>
/// The TTLs a record can have.
/// </summary>
public static class RecordTtl
{
	/// <summary>
	/// The TTLs to choose from, in seconds: those 1984 FreeDNS offers, plus 60.
	/// </summary>
	public static readonly ImmutableArray<uint> Allowed =
		[60, 120, 300, 900, 1800, 3600, 10800, 21600, 86400];

	/// <summary>
	/// The TTL to suggest for a record that uses DDNS, so that a new address is soon seen everywhere.
	/// </summary>
	public const uint Ddns =
		300;

	/// <summary>
	/// Return the longest TTL to choose from that is no longer than another.
	/// </summary>
	/// <param name="ttl">The other, in seconds.</param>
	/// <returns>The TTL, or the shortest there is if they are all longer.</returns>
	public static uint RoundDown(uint ttl) =>
		Allowed.Where(x => x <= ttl).DefaultIfEmpty(Allowed[0]).Max();
}

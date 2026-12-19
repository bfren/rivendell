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
}

// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;

namespace Rivendell.Data;

/// <summary>
/// Every migration, one per file. They are listed here by hand because finding them by reflection, as
/// SimpleMigrations does, fails under Native AOT (#10).
/// </summary>
internal static partial class Migrations
{
	/// <summary>
	/// Gets every migration, in order. Never change or remove one that has shipped: add another.
	/// </summary>
	/// <remarks>
	/// A property, not a field: static fields in different files are set in no defined order, so a field here could
	/// copy the migrations before they exist.
	/// </remarks>
	internal static ImmutableArray<Migration> All =>
		[
			AddZoneTables,
			AddPendingReload,
			MoveKeysToZones,
			AddActivity,
			AddTsigSupport,
			KeepProviderIds,
			AddOmittedNameservers,
		];
}

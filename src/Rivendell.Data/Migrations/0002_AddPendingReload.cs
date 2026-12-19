// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.Data;

internal static partial class Migrations
{
	// a table, not a column on zone, so that it can name a zone that has been removed (#11)
	private static readonly Migration AddPendingReload =
		new(2, "Add the table of zones that BIND has not reloaded", """
			CREATE TABLE pending_reload (
			    zone_name TEXT NOT NULL PRIMARY KEY
			) STRICT;
			""");
}

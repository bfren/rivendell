// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.Data;

internal static partial class Migrations
{
	// it holds the zone's name, not its ID, so that what happened to a removed zone stays (#181). The versions that
	// are there already are copied in, worded as Publish words a new one
	private static readonly Migration AddActivity =
		new(4, "Add the table of what happened across all zones", """
			CREATE TABLE activity (
			    id        INTEGER PRIMARY KEY,
			    at        TEXT NOT NULL,
			    zone_name TEXT NULL,
			    what      TEXT NOT NULL
			) STRICT;

			INSERT INTO activity (at, zone_name, what)
			SELECT s.created_at, z.name, 'New version with serial ' || s.serial || ' (' || s.reason || ')'
			FROM snapshot s
			JOIN zone z ON z.id = s.zone_id
			ORDER BY s.id;
			""");
}

// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.Data;

internal static partial class Migrations
{
	// providers can be deleted now, so AUTOINCREMENT is needed here too, or an old browser tab could change or delete a
	// new provider that got the ID of a deleted one (#228). SQLite can't add it to a table, so this makes the table
	// again. Zones refer to it, so that is only checked once every row is back
	private static readonly Migration KeepProviderIds =
		new(6, "Never use the ID of a deleted provider again", """
			PRAGMA defer_foreign_keys = ON;
			CREATE TEMP TABLE old_provider AS SELECT * FROM provider;
			DROP TABLE provider;
			CREATE TABLE provider (
			    id             INTEGER PRIMARY KEY AUTOINCREMENT,
			    name           TEXT    NOT NULL UNIQUE,
			    ns_names       TEXT    NOT NULL,
			    ns_addresses   TEXT    NOT NULL,
			    transfer_ips   TEXT    NOT NULL,
			    notify_ips     TEXT    NOT NULL,
			    kind           TEXT    NOT NULL DEFAULT 'other',
			    supports_tsig  INTEGER NOT NULL DEFAULT 1
			) STRICT;
			INSERT INTO provider (id, name, ns_names, ns_addresses, transfer_ips, notify_ips, kind, supports_tsig)
			SELECT id, name, ns_names, ns_addresses, transfer_ips, notify_ips, kind, supports_tsig FROM old_provider;
			DROP TABLE old_provider;
			""");
}

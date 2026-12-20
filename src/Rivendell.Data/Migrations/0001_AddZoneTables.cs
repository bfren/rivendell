// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.Data;

internal static partial class Migrations
{
	// STRICT makes SQLite refuse a value of the wrong type, and AUTOINCREMENT never gives the ID of a deleted zone
	// or record to a new one, so an old browser tab can't edit the wrong one
	private static readonly Migration AddZoneTables =
		new(1, "Add the zone tables", """
			CREATE TABLE zone (
			    id            INTEGER PRIMARY KEY AUTOINCREMENT,
			    name          TEXT    NOT NULL UNIQUE,
			    serial        INTEGER NOT NULL,
			    default_ttl   INTEGER NOT NULL,
			    soa_rname     TEXT    NOT NULL,
			    soa_refresh   INTEGER NOT NULL,
			    soa_retry     INTEGER NOT NULL,
			    soa_expire    INTEGER NOT NULL,
			    soa_minimum   INTEGER NOT NULL,
			    dnssec        TEXT    NOT NULL,
			    created_at    TEXT    NOT NULL,
			    updated_at    TEXT    NOT NULL
			) STRICT;

			CREATE TABLE record (
			    id        INTEGER PRIMARY KEY AUTOINCREMENT,
			    zone_id   INTEGER NOT NULL REFERENCES zone(id) ON DELETE CASCADE,
			    name      TEXT    NOT NULL,
			    type      TEXT    NOT NULL,
			    ttl       INTEGER NOT NULL,
			    rdata     TEXT    NOT NULL,
			    ddns      TEXT    NULL,
			    comment   TEXT    NULL,
			    UNIQUE (zone_id, name, type, rdata)
			) STRICT;

			CREATE TABLE provider (
			    id            INTEGER PRIMARY KEY,
			    name          TEXT NOT NULL UNIQUE,
			    ns_names      TEXT NOT NULL,
			    ns_addresses  TEXT NOT NULL,
			    transfer_ips  TEXT NOT NULL,
			    notify_ips    TEXT NOT NULL,
			    tsig_key      TEXT NOT NULL
			) STRICT;

			CREATE TABLE zone_provider (
			    zone_id     INTEGER NOT NULL REFERENCES zone(id) ON DELETE CASCADE,
			    provider_id INTEGER NOT NULL REFERENCES provider(id),
			    position    INTEGER NOT NULL,
			    PRIMARY KEY (zone_id, provider_id),
			    UNIQUE (zone_id, position)
			) STRICT;

			CREATE TABLE snapshot (
			    id           INTEGER PRIMARY KEY,
			    zone_id      INTEGER NOT NULL REFERENCES zone(id) ON DELETE CASCADE,
			    serial       INTEGER NOT NULL,
			    created_at   TEXT    NOT NULL,
			    reason       TEXT    NOT NULL,
			    records_json TEXT    NOT NULL,
			    zone_text    TEXT    NOT NULL
			) STRICT;

			CREATE TABLE setting (
			    key   TEXT NOT NULL PRIMARY KEY,
			    value TEXT NOT NULL
			) STRICT;
			""");
}

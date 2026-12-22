// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.Data;

internal static partial class Migrations
{
	// a key belongs to a zone at a provider, not to the provider (#69). The keys there are keep their names, because the
	// providers use them already, and ZoneStore.AddSecretAsync adds their secrets
	private static readonly Migration MoveKeysToZones =
		new(3, "Give each zone its own key at each provider", """
			ALTER TABLE zone_provider ADD COLUMN tsig_key TEXT NOT NULL DEFAULT '';
			ALTER TABLE zone_provider ADD COLUMN tsig_secret TEXT NULL;
			UPDATE zone_provider
			SET tsig_key = (SELECT p.tsig_key FROM provider p WHERE p.id = zone_provider.provider_id);
			ALTER TABLE provider DROP COLUMN tsig_key;

			ALTER TABLE provider ADD COLUMN kind TEXT NOT NULL DEFAULT 'other';
			UPDATE provider SET kind = 'hetzner' WHERE ns_names LIKE '%"ns1.first-ns.de."%';
			UPDATE provider SET kind = 'hurricane' WHERE ns_names LIKE '%"ns1.he.net."%';
			""");
}

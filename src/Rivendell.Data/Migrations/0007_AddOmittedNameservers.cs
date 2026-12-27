// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.Data;

internal static partial class Migrations
{
	// none, so that every zone goes on publishing what it does now (#249)
	private static readonly Migration AddOmittedNameservers =
		new(7, "Add the nameservers that a zone leaves out", """
			ALTER TABLE zone_provider ADD COLUMN omitted_ns TEXT NOT NULL DEFAULT '[]';
			""");
}

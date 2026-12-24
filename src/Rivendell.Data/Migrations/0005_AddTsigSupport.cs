// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.Data;

internal static partial class Migrations
{
	// every provider needed a key until now, so none may be let in without one until someone says so (#215)
	private static readonly Migration AddTsigSupport =
		new(5, "Add whether a provider supports TSIG", """
			ALTER TABLE provider ADD COLUMN supports_tsig INTEGER NOT NULL DEFAULT 1;
			""");
}

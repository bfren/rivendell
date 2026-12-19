// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.App;

namespace Rivendell.Web;

internal static class Config
{
	/// <summary>
	/// Reads settings by key (the configuration indexer is AOT-safe; binding to objects is not).
	/// Environment: <c>Rivendell__Database=/data/rivendell.db</c>.
	/// </summary>
	public static Settings ReadSettings(IConfiguration config) =>
		new("Data Source=" + (config["Rivendell:Database"] ?? "rivendell.db"));
}

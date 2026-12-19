// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.App;

namespace Rivendell.Web;

internal static class Config
{
	/// <summary>
	/// Reads settings by key (the configuration indexer is AOT-safe; binding to objects is not).
	/// Environment: <c>Rivendell__Database=/data/rivendell.db</c>,
	/// <c>Rivendell__BindDirectory=/var/lib/rivendell/bind</c>.
	/// </summary>
	public static Settings ReadSettings(IConfiguration config) =>
		new(
			"Data Source=" + ReadDatabase(config),
			Path.GetFullPath(config["Rivendell:BindDirectory"] ?? "bind"));

	/// <summary>
	/// Reads who can use the app. <c>Rivendell__UserHeader</c> is the proxy's header. <c>Rivendell__DevUser</c> lets
	/// requests without it in, but only in the Development environment, so it can't open up a real one.
	/// </summary>
	public static Access ReadAccess(IConfiguration config, IHostEnvironment environment) =>
		new(
			config["Rivendell:UserHeader"] ?? "X-authentik-username",
			environment.IsDevelopment() ? config["Rivendell:DevUser"] ?? "" : "");

	/// <summary>
	/// Returns the folder for the keys that protect antiforgery tokens: <c>keys</c>, beside the database.
	/// </summary>
	public static DirectoryInfo ReadKeys(IConfiguration config) =>
		new(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ReadDatabase(config))) ?? ".", "keys"));

	private static string ReadDatabase(IConfiguration config) =>
		config["Rivendell:Database"] ?? "rivendell.db";
}

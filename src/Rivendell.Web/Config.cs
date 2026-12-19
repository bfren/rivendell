// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using Rivendell.App;

namespace Rivendell.Web;

internal static class Config
{
	/// <summary>
	/// Reads settings by key (the configuration indexer is AOT-safe; binding to objects is not).
	/// Environment: <c>Rivendell__Database=/data/rivendell.db</c>,
	/// <c>Rivendell__BindDirectory=/var/lib/rivendell/bind</c>, <c>Rivendell__HomeServer=10.99.0.2:5353</c>.
	/// </summary>
	public static Settings ReadSettings(IConfiguration config) =>
		new(
			"Data Source=" + ReadDatabase(config),
			Path.GetFullPath(config["Rivendell:BindDirectory"] ?? "bind"),
			ReadHomeServer(config["Rivendell:HomeServer"] ?? "10.99.0.2:5353"));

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

	private static IPEndPoint ReadHomeServer(string text) =>
		IPEndPoint.TryParse(text, out var server) && server.Port > 0
			? server
			: throw new InvalidOperationException(
				$"Rivendell__HomeServer is '{text}', but must be an address and port, such as 10.99.0.2:5353.");

	private static string ReadDatabase(IConfiguration config) =>
		config["Rivendell:Database"] ?? "rivendell.db";
}

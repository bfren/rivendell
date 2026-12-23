// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Globalization;
using System.Net;
using Rivendell.App;
using Rivendell.Bind;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Web;

internal static class Config
{
	/// <summary>
	/// Reads settings by key (the configuration indexer is AOT-safe; binding to objects is not).
	/// Environment: <c>Rivendell__Database=/data/rivendell.db</c>,
	/// <c>Rivendell__BindDirectory=/var/lib/rivendell/bind</c>, <c>Rivendell__HomeServer=10.18.7.2:5353</c>,
	/// <c>Rivendell__Relay=http://10.18.7.1:8080</c>, <c>Rivendell__PrimaryAddress=192.0.2.1</c>,
	/// <c>Rivendell__KeysDirectory=/etc/bind/keys</c>, <c>Rivendell__NtfyUrl=https://ntfy.sh/my-topic</c>,
	/// <c>Rivendell__NtfyToken=tk_…</c>, <c>Rivendell__BindAlertAfter=00:10:00</c>.
	/// </summary>
	public static Settings ReadSettings(IConfiguration config) =>
		new(
			"Data Source=" + ReadDatabase(config),
			Path.GetFullPath(config["Rivendell:BindDirectory"] ?? "bind"),
			ReadHomeServer(config["Rivendell:HomeServer"] ?? "10.18.7.2:5353"),
			ReadRelay(config["Rivendell:Relay"] ?? "http://10.18.7.1:8080"),
			ReadPrimaryAddress(config["Rivendell:PrimaryAddress"]),
			config["Rivendell:KeysDirectory"] ?? "/etc/bind/keys",
			ReadNtfy(ReadIfSet(config, "Rivendell:NtfyUrl"), ReadIfSet(config, "Rivendell:NtfyToken")),
			ReadBindAlertAfter(ReadIfSet(config, "Rivendell:BindAlertAfter")));

	/// <summary>
	/// Reads who can use the app. <c>Rivendell__UserHeader</c> is the proxy's header. <c>Rivendell__DevUser</c> lets
	/// requests without it in, but only in the Development environment, so it can't open up a real one.
	/// </summary>
	public static Access ReadAccess(IConfiguration config, IHostEnvironment environment) =>
		new(
			config["Rivendell:UserHeader"] ?? "X-authentik-username",
			environment.IsDevelopment() ? config["Rivendell:DevUser"] ?? "" : "");

	private static IPEndPoint ReadHomeServer(string text) =>
		IPEndPoint.TryParse(text, out var server) && server.Port > 0
			? server
			: throw new InvalidOperationException(
				$"Rivendell__HomeServer is '{text}', but must be an address and port, such as 10.18.7.2:5353.");

	private static Uri ReadRelay(string text) =>
		Uri.TryCreate(text, UriKind.Absolute, out var relay) && relay.Scheme == Uri.UriSchemeHttp
			? relay
			: throw new InvalidOperationException(
				$"Rivendell__Relay is '{text}', but must be an address such as http://10.18.7.1:8080.");

	// as strict as an address in a record, because the names of keys for Hetzner are made from it
	private static Maybe<IPAddress> ReadPrimaryAddress(string? text) =>
		string.IsNullOrEmpty(text)
			? M.None
			: RDataText.Parse("A", text) is Ok<RData>(A(var address))
				? address
				: throw new InvalidOperationException(
					$"Rivendell__PrimaryAddress is '{text}', but must be the remote's public IPv4 address.");

	// the values are left out of the messages, which are logged
	private static Maybe<NtfyTopic> ReadNtfy(Maybe<string> url, Maybe<string> token) =>
		(url, token) switch
		{
			(Some<string>(var address), Some<string>(var secret)) => new NtfyTopic(ReadTopic(address), secret),
			(None, None) => M.None,
			_ => throw new InvalidOperationException(
				"Rivendell__NtfyUrl and Rivendell__NtfyToken must both be set, or neither."),
		};

	private static Uri ReadTopic(string text) =>
		Uri.TryCreate(text, UriKind.Absolute, out var topic)
			&& (topic.Scheme == Uri.UriSchemeHttps || topic.Scheme == Uri.UriSchemeHttp)
				? topic
				: throw new InvalidOperationException(
					"Rivendell__NtfyUrl must be a topic's address, such as https://ntfy.sh/my-topic.");

	private static TimeSpan ReadBindAlertAfter(Maybe<string> text) =>
		text.Match(
			fNone: () => Alerter.DefaultBindLimit,
			fSome: x => M.Parse<TimeSpan>(x, CultureInfo.InvariantCulture)
				.Filter(time => time >= TimeSpan.Zero)
				.UnwrapOrElse(() => throw new InvalidOperationException(
					$"Rivendell__BindAlertAfter is '{x}', but must be a time such as 00:10:00.")));

	// Docker Compose gives an empty value for a setting that isn't in .env
	private static Maybe<string> ReadIfSet(IConfiguration config, string key) =>
		M.Wrap(config[key]).Filter(x => x.Length > 0);

	private static string ReadDatabase(IConfiguration config) =>
		config["Rivendell:Database"] ?? "rivendell.db";
}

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
	// long enough that it can't be guessed, if it is random
	private const int MinSecretLength =
		32;

	/// <summary>
	/// Reads settings by key (the configuration indexer is AOT-safe; binding to objects is not).
	/// Environment: <c>Rivendell__Database=/data/rivendell.db</c>,
	/// <c>Rivendell__BindDirectory=/var/lib/rivendell/bind</c>, <c>Rivendell__HomeServer=10.18.7.2:5353</c>,
	/// <c>Rivendell__Relay=http://10.18.7.1:8080</c>, <c>Rivendell__PrimaryAddress=192.0.2.1</c>,
	/// <c>Rivendell__KeysDirectory=/etc/bind/keys</c>, <c>Rivendell__NtfyUrl=https://ntfy.sh/my-topic</c>,
	/// <c>Rivendell__NtfyToken=tk_…</c>, <c>Rivendell__NtfyAllowHttp=true</c>,
	/// <c>Rivendell__BindAlertAfter=00:10:00</c>, <c>Rivendell__BackupDirectory=/backup</c>,
	/// <c>Rivendell__BackupKeepSeconds=2419200</c>.
	/// </summary>
	public static Settings ReadSettings(IConfiguration config) =>
		new(
			"Data Source=" + ReadDatabase(config),
			Path.GetFullPath(config["Rivendell:BindDirectory"] ?? "bind"),
			ReadHomeServer(config["Rivendell:HomeServer"] ?? "10.18.7.2:5353"),
			ReadRelay(config["Rivendell:Relay"] ?? "http://10.18.7.1:8080"),
			ReadPrimaryAddress(ReadIfSet(config, "Rivendell:PrimaryAddress")),
			config["Rivendell:KeysDirectory"] ?? "/etc/bind/keys",
			ReadNtfy(
				ReadIfSet(config, "Rivendell:NtfyUrl"),
				ReadIfSet(config, "Rivendell:NtfyToken"),
				config["Rivendell:NtfyAllowHttp"] == "true"),
			ReadBindAlertAfter(ReadIfSet(config, "Rivendell:BindAlertAfter")),
			config["Rivendell:BackupDirectory"] ?? "/backup",
			ReadBackupKeepFor(ReadIfSet(config, "Rivendell:BackupKeepSeconds")));

	/// <summary>
	/// Reads who can use the app. <c>Rivendell__UserHeader</c> is the proxy's header, and
	/// <c>Rivendell__ProxySecret</c> is what the proxy sends to show that a request came through it.
	/// <c>Rivendell__DevUser</c> lets requests without them in, but only in the Development environment, so it can't
	/// open up a real one.
	/// </summary>
	/// <exception cref="InvalidOperationException">
	/// The secret is shorter than <see cref="MinSecretLength"/>, unless there is none in the Development environment.
	/// </exception>
	public static Access ReadAccess(IConfiguration config, IHostEnvironment environment) =>
		new(
			config["Rivendell:UserHeader"] ?? "X-authentik-username",
			ReadProxySecret(config["Rivendell:ProxySecret"] ?? "", environment.IsDevelopment()),
			environment.IsDevelopment() ? config["Rivendell:DevUser"] ?? "" : "");

	// the stand-in user needs no proxy, so only Development can do without. The value is left out of the message, which
	// is logged (#150)
	private static string ReadProxySecret(string text, bool development) =>
		text.Length >= MinSecretLength || (development && text.Length == 0)
			? text
			: throw new InvalidOperationException(
				$"Rivendell__ProxySecret must have at least {MinSecretLength} characters. './rv home' makes one.");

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
	private static Maybe<IPAddress> ReadPrimaryAddress(Maybe<string> text) =>
		text.Map(x => RDataText.Parse("A", x) is Ok<RData>(A(var address))
			? address
			: throw new InvalidOperationException(
				$"Rivendell__PrimaryAddress is '{x}', but must be the remote's public IPv4 address."));

	// the values are left out of the messages, which are logged
	private static Maybe<NtfyTopic> ReadNtfy(Maybe<string> url, Maybe<string> token, bool allowHttp) =>
		(url, token) switch
		{
			(Some<string>(var address), Some<string>(var secret)) => new NtfyTopic(ReadTopic(address, allowHttp), secret),
			(None, None) => M.None,
			_ => throw new InvalidOperationException(
				"Rivendell__NtfyUrl and Rivendell__NtfyToken must both be set, or neither."),
		};

	// over plain http the token goes unencrypted with every alert, so that has to be asked for (#153)
	private static Uri ReadTopic(string text, bool allowHttp) =>
		Uri.TryCreate(text, UriKind.Absolute, out var topic)
			&& (topic.Scheme == Uri.UriSchemeHttps || (allowHttp && topic.Scheme == Uri.UriSchemeHttp))
				? topic
				: throw new InvalidOperationException(
					"Rivendell__NtfyUrl must be a topic's https address, such as https://ntfy.sh/my-topic. For plain "
					+ "http, to an ntfy on your own network, set Rivendell__NtfyAllowHttp=true (NTFY_ALLOW_HTTP in .env).");

	private static TimeSpan ReadBindAlertAfter(Maybe<string> text) =>
		text.Match(
			fNone: () => Alerter.DefaultBindLimit,
			fSome: x => M.Parse<TimeSpan>(x, CultureInfo.InvariantCulture)
				.Filter(time => time >= TimeSpan.Zero)
				.UnwrapOrElse(() => throw new InvalidOperationException(
					$"Rivendell__BindAlertAfter is '{x}', but must be a time such as 00:10:00.")));

	// in the image, the service's start script (overlay) makes this from Rivendell__BackupKeepFor (#287)
	private static TimeSpan ReadBackupKeepFor(Maybe<string> text) =>
		text.Match(
			fNone: () => GetBackups.DefaultKeepFor,
			fSome: x => M.Parse<long>(x, CultureInfo.InvariantCulture)
				.Filter(seconds => seconds >= 0)
				.Map(seconds => TimeSpan.FromSeconds(seconds))
				.UnwrapOrElse(() => throw new InvalidOperationException(
					$"Rivendell__BackupKeepSeconds is '{x}', but must be a whole number, such as 2419200.")));

	// Docker Compose gives an empty value for a setting that isn't in .env
	private static Maybe<string> ReadIfSet(IConfiguration config, string key) =>
		M.Wrap(config[key]).Filter(x => x.Length > 0);

	private static string ReadDatabase(IConfiguration config) =>
		config["Rivendell:Database"] ?? "rivendell.db";
}

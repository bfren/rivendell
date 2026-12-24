// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Domain;

/// <summary>
/// Where BIND finds the rendered files.
/// </summary>
/// <param name="Directory">
/// The directory the app and BIND share, with no trailing slash. Both must see it at the same path.
/// </param>
public sealed record BindPaths(string Directory)
{
	/// <summary>
	/// Gets the path of <c>zones.conf</c>.
	/// </summary>
	public string ConfPath =>
		Directory + "/zones.conf";

	/// <summary>
	/// Gets the path of the log that <c>named.conf</c> tells BIND to write about transfers (#76).
	/// </summary>
	public string LogPath =>
		Directory + "/log/transfers.log";

	/// <summary>
	/// Return the path of a zone's file.
	/// </summary>
	/// <param name="name">The zone name.</param>
	/// <returns>The path.</returns>
	public string ZonePath(DomainName name) =>
		Directory + "/zones/" + name.Value.TrimEnd('.') + ".db";
}

/// <summary>
/// The <c>zones.conf</c> that <c>named.conf</c> includes.
/// </summary>
public static class ZonesConf
{
	/// <summary>
	/// Render the keys, then one block per zone in order of name. The keys are in the same file as the zones that use
	/// them, so that BIND can never have one without the other (#69).
	/// </summary>
	/// <remarks>
	/// Whoever controls the relay can forge an address, so only a provider that is marked as not supporting TSIG is let
	/// in by its address alone (#215). A key whose secret has not been found is left out, and so is its provider: BIND
	/// refuses a whole configuration that names a key it doesn't have, which would stop every other zone from changing
	/// too. A comment says so, which <c>./rv check</c> looks for.
	/// </remarks>
	/// <param name="zones">Zones that <see cref="ZoneRules.Validate"/> found no errors in.</param>
	/// <param name="paths">Where the zone files are.</param>
	/// <returns>The file, with LF line endings.</returns>
	public static string Render(IEnumerable<Zone> zones, BindPaths paths)
	{
		ImmutableArray<Zone> sorted = [.. zones.OrderBy(z => z.Name.Value, StringComparer.Ordinal)];

		// two keys with one name and different secrets are both written, so that named-checkconf refuses them
		var keys = sorted
			.SelectMany(z => z.Providers)
			.Where(p => p.Provider.SupportsTsig)
			.FilterMap(p => p.Key.Secret.Map(secret => (p.Key.Name, Secret: secret)))
			.DistinctBy(x => (x.Name.ToUpperInvariant(), x.Secret)) // BIND ignores case in a key's name
			.Select(x => $"key \"{x.Name}\" {{ algorithm hmac-sha256; secret \"{x.Secret}\"; }};\n");

		var lost = sorted.SelectMany(z => z.Providers
			.Where(p => p.Provider.SupportsTsig && p.Key.Secret is None)
			.Select(p => $"// {z.Name.Value.TrimEnd('.')} has no secret for its key {p.Key.Name}\n"));

		return string.Join('\n', [.. lost, .. keys, .. sorted.Select(z => Block(z, paths))]);
	}

	/// <summary>
	/// Render a file that checks a <c>zones.conf</c> with <c>named-checkconf</c>. Alone, it can't be checked, because
	/// the policy it uses is defined in <c>named.conf</c>. This defines one with the same name.
	/// </summary>
	/// <param name="confPath">The path of the file to check.</param>
	/// <returns>The file, with LF line endings.</returns>
	public static string RenderCheck(string confPath) =>
		$$"""
            dnssec-policy "rivendell" { keys { csk lifetime unlimited algorithm ecdsap256sha256; }; };
            include "{{confPath}}";

            """.ReplaceLineEndings("\n");

	private static string Block(Zone zone, BindPaths paths)
	{
		var name = zone.Name.Value.TrimEnd('.');
		ImmutableArray<ZoneProvider> providers =
			[.. zone.Providers.Where(p => !p.Provider.SupportsTsig || p.Key.Secret is Some<string>)];
		var transfers = providers
			.SelectMany(p => p.Provider.SupportsTsig
				? [$"key \"{p.Key.Name}\";"]
				: p.Provider.TransfersFrom.Select(ip => $"{ip};"))
			.Distinct();
		var notifies = providers
			.SelectMany(p => p.Provider.Notifies.Select(ip =>
				p.Provider.SupportsTsig ? $"{ip} key \"{p.Key.Name}\";" : $"{ip};"))
			.Distinct();

		// inline-signing is harmless while the policy is none, so only the policy changes with the DNSSEC state
		return $$"""
            zone "{{name}}" {
                type primary;
                file "{{paths.ZonePath(zone.Name)}}";
                inline-signing yes;
                dnssec-policy {{Policy(zone.Dnssec)}};
                allow-transfer { {{string.Join(' ', transfers)}} };
                also-notify { {{string.Join(' ', notifies)}} };
            };

            """.ReplaceLineEndings("\n");
	}

	// 'insecure' removes signatures gracefully. Going straight to 'none' would make the zone bogus (#122)
	private static string Policy(DnssecState state) =>
		state switch
		{
			DnssecState.Off => "none",
			DnssecState.Signing or DnssecState.AwaitingDs or DnssecState.Secure => "\"rivendell\"",
			DnssecState.Unsigning => "insecure",
			_ => throw new ArgumentOutOfRangeException(nameof(state), state, "Not a DNSSEC state"), // an enum is open
		};
}

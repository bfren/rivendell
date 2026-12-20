// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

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
	/// Return the path of a zone's file.
	/// </summary>
	/// <param name="name">The zone name.</param>
	/// <returns>The path.</returns>
	public string ZonePath(DomainName name) =>
		Directory + "/zones/" + name.Value.TrimEnd('.') + ".db";
}

/// <summary>
/// The <c>zones.conf</c> that <c>named.conf</c> includes (design §3.4).
/// </summary>
public static class ZonesConf
{
	/// <summary>
	/// Render one block per zone, in order of name.
	/// </summary>
	/// <param name="zones">Zones that <see cref="ZoneRules.Validate"/> found no errors in.</param>
	/// <param name="paths">Where the zone files are.</param>
	/// <returns>The file, with LF line endings.</returns>
	public static string Render(IEnumerable<Zone> zones, BindPaths paths) =>
		string.Join('\n', zones.OrderBy(z => z.Name.Value, StringComparer.Ordinal).Select(z => Block(z, paths)));

	/// <summary>
	/// Render a file that checks a <c>zones.conf</c> with <c>named-checkconf</c>. Alone, it can't be checked, because
	/// the keys and policy it uses are defined in <c>named.conf</c>. This defines them with made-up values, so the
	/// app never needs the secrets.
	/// </summary>
	/// <param name="zones">The zones in the file.</param>
	/// <param name="confPath">The path of the file to check.</param>
	/// <returns>The file, with LF line endings.</returns>
	public static string RenderCheck(IEnumerable<Zone> zones, string confPath)
	{
		var keys = zones
			.SelectMany(z => z.Providers)
			.Select(p => p.TsigKey)
			.Distinct(StringComparer.OrdinalIgnoreCase) // as BIND compares them
			.Select(key => $"key \"{key}\" {{ algorithm hmac-sha256; secret \"AAAA\"; }};\n");

		return $$"""
            {{string.Concat(keys)}}dnssec-policy "rivendell" { keys { csk lifetime unlimited algorithm ecdsap256sha256; }; };
            include "{{confPath}}";

            """.ReplaceLineEndings("\n");
	}

	private static string Block(Zone zone, BindPaths paths)
	{
		var name = zone.Name.Value.TrimEnd('.');
		var transfers = zone.Providers.Select(p => $"key \"{p.TsigKey}\";").Distinct();
		var notifies = zone.Providers
			.SelectMany(p => p.NotifyIps.Select(ip => $"{ip} key \"{p.TsigKey}\";"))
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

	// 'insecure' removes signatures gracefully. Going straight to 'none' would make the zone bogus (design §6.2)
	private static string Policy(DnssecState state) =>
		state switch
		{
			DnssecState.Off => "none",
			DnssecState.Signing or DnssecState.AwaitingDs or DnssecState.Secure => "\"rivendell\"",
			DnssecState.Unsigning => "insecure",
			_ => throw new ArgumentOutOfRangeException(nameof(state), state, "Not a DNSSEC state"), // an enum is open
		};
}

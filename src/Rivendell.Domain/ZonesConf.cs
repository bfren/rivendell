using Wrap;

namespace Rivendell.Domain;

/// <summary>
/// Where BIND finds the rendered files.
/// </summary>
/// <param name="ZonesDirectory">The directory of zone files, with no trailing slash.</param>
public sealed record BindPaths(string ZonesDirectory);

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

    private static string Block(Zone zone, BindPaths paths)
    {
        var name = zone.Name.Value.TrimEnd('.');
        var transfers = zone.Providers.SelectMany(Transfers).Distinct().ToList();
        var notifies = zone.Providers.SelectMany(Notifies).Distinct().ToList();

        // inline-signing is harmless while the policy is none, so only the policy changes with the DNSSEC state
        return $$"""
            zone "{{name}}" {
                type primary;
                file "{{paths.ZonesDirectory}}/{{name}}.db";
                inline-signing yes;
                dnssec-policy {{Policy(zone.Dnssec)}};
                allow-transfer { {{string.Join(' ', transfers.DefaultIfEmpty("none;"))}} };
                also-notify { {{string.Join(' ', notifies)}} };
            };

            """.ReplaceLineEndings("\n");
    }

    // a provider with a key must use it: its addresses alone are not enough
    private static IEnumerable<string> Transfers(Provider provider) =>
        provider.TsigKey is Some<string>(var key)
            ? [$"key \"{key}\";"]
            : provider.TransferIps.Select(ip => $"{ip};");

    private static IEnumerable<string> Notifies(Provider provider) =>
        provider.TsigKey is Some<string>(var key)
            ? provider.NotifyIps.Select(ip => $"{ip} key \"{key}\";")
            : provider.NotifyIps.Select(ip => $"{ip};");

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

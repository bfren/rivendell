using System.Net;

namespace Rivendell.Domain.Tests;

/// <summary>
/// A valid example zone, to change one thing about in each test.
/// </summary>
internal static class Zones
{
    internal static readonly DomainName ExampleCom =
        Name("example.com");

    internal static readonly Provider Hetzner = new(
        Id: 1,
        Name: "Hetzner",
        NsNames: [Name("ns1.first-ns.de"), Name("robotns2.second-ns.de")],
        NsAddresses: [],
        TransferIps: [IPAddress.Parse("213.239.242.238")],
        NotifyIps: [IPAddress.Parse("213.239.242.238"), IPAddress.Parse("213.133.100.103")],
        TsigKey: "hetzner-xfr");

    internal static readonly Provider FreeDns = new(
        Id: 2,
        Name: "1984",
        NsNames: [Name("ns0.1984.is")],
        NsAddresses: [],
        TransferIps: [IPAddress.Parse("93.95.224.6")],
        NotifyIps: [IPAddress.Parse("93.95.224.6")],
        TsigKey: M.None);

    internal static DomainName Name(string name) =>
        DomainName.Parse(name).AssertOk();

    internal static Record Rec(long id, string name, string type, string data, uint ttl = 3600) =>
        new(id, OwnerName.Parse(name).AssertOk(), ttl, RDataText.Parse(type, data).AssertOk(), M.None);

    internal static Zone With(params Record[] records) =>
        new(
            Id: 1,
            Name: ExampleCom,
            Serial: 2026121901,
            DefaultTtl: 3600,
            Soa: new(Name("hostmaster.example.com"), 3600, 600, 2419200, 300),
            Dnssec: DnssecState.Off,
            Providers: [Hetzner, FreeDns],
            Records: [.. records]);
}

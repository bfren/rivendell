// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;

namespace Rivendell.Domain.Tests;

/// <summary>
/// A valid example zone, to change one thing about in each test.
/// </summary>
internal static class Zones
{
	/// <summary>
	/// What FreeDNS's axfr view shows: two real zones made into one, with other names, addresses and keys, but the
	/// same spacing.
	/// </summary>
	internal const string FreeDnsAxfr =
		"""
		example.com.        86400    IN    SOA    ns0.1984.is. hostmaster.1984.is. 2021091238 3600 1800 1209600 3600
		example.com.        900    IN    TXT    "MS=ms00000000"
		example.com.        900    IN    TXT    "v=spf1 include:spf.example.net -all"
		example.com.        900    IN    MX    10 example-com.mail.example.net.
		example.com.        900    IN    A    192.0.2.10
		example.com.        86400    IN    NS    ns0.1984.is.
		example.com.        86400    IN    NS    ns1.1984.is.
		example.com.        86400    IN    NS    ns1.1984hosting.com.
		example.com.        86400    IN    NS    ns2.1984.is.
		example.com.        86400    IN    NS    ns2.1984hosting.com.
		*.example.com.        86400    IN    CNAME    example.com.
		_atproto.example.com.    900    IN    TXT    "did=did:plc:000000000000000000000000"
		_dmarc.example.com.    900    IN    TXT    "v=DMARC1; p=none; pct=100"
		_github-pages-challenge-example.example.com. 900 IN    TXT "000000000000000000000000000000"
		selector1._domainkey.example.com.    900 IN    CNAME    selector1-example-com._domainkey.tenant.example.net.
		0123456789abcdef0123456789abcdef.example.com. 900    IN CNAME 0123456789abcdef0123456789abcdef.ca.example.net.
		autodiscover.example.com.    900    IN    CNAME    autodiscover.example.net.
		git.example.com.        900    IN    CNAME    server.example.com.
		server.example.com.    900    IN    A    192.0.2.11
		www.example.com.        86400    IN    CNAME    example.com.
		example.com.        86400    IN    SOA    ns0.1984.is. hostmaster.1984.is. 2021091238 3600 1800 1209600 3600
		""";

	internal static readonly DomainName ExampleCom =
		Name("example.com");

	internal static readonly Provider Hetzner = new(
		Id: 1,
		ProviderKind.Hetzner,
		Name: "Hetzner",
		NsNames: [Name("ns1.first-ns.de"), Name("robotns2.second-ns.de")],
		NsAddresses: [],
		TransferIps: [IPAddress.Parse("213.239.242.238")],
		NotifyIps: [IPAddress.Parse("213.239.242.238"), IPAddress.Parse("213.133.100.103")]);

	internal static readonly Provider FreeDns = new(
		Id: 2,
		ProviderKind.Other,
		Name: "1984",
		NsNames: [Name("ns0.1984.is")],
		NsAddresses: [],
		TransferIps: [IPAddress.Parse("93.95.224.6")],
		NotifyIps: [IPAddress.Parse("93.95.224.6")]);

	/// <summary>
	/// A provider as a zone uses it, with a key.
	/// </summary>
	internal static ZoneProvider Use(Provider provider, string key = "", string secret = "c2VjcmV0c2VjcmV0") =>
		new(provider, new(key.Length > 0 ? key : provider.Name.ToLowerInvariant() + "-xfr", secret));

	internal static DomainName Name(string name) =>
		DomainName.Parse(name).AssertOk();

	internal static Record Rec(long id, string name, string type, string data, uint ttl = 3600) =>
		new(id, OwnerName.Parse(name).AssertOk(), ttl, RDataText.Parse(type, data).AssertOk(), M.None, M.None);

	internal static Zone With(params Record[] records) =>
		new(
			Id: 1,
			Name: ExampleCom,
			Serial: 2026121901,
			DefaultTtl: 3600,
			Soa: new(Name("hostmaster.example.com"), 3600, 600, 2419200, 300),
			Dnssec: DnssecState.Off,
			Providers: [Use(Hetzner), Use(FreeDns)],
			Records: [.. records]);
}

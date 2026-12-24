// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using static Rivendell.Domain.Tests.Zones;

using System.Net;

namespace Rivendell.Domain.Tests;

public class RenderingTests
{
	private const string Header = """
        $ORIGIN example.com.
        $TTL 3600
        @ IN SOA ns1.first-ns.de. hostmaster.example.com. (
            2026121901 ; serial
            3600 ; refresh
            600 ; retry
            2419200 ; expire
            300 ) ; negative-cache TTL
        @ 86400 IN NS ns1.first-ns.de.
        @ 86400 IN NS robotns2.second-ns.de.
        @ 86400 IN NS ns0.1984.is.

        """;

	// git may check these files out with CRLF, but the output is always LF
	private static string Lf(string text) =>
		text.ReplaceLineEndings("\n");

	[Fact]
	public void ZoneFile_With_No_Records()
	{
		// Act & Assert
		Assert.Equal(Lf(Header), ZoneFile.Render(With()));
	}

	[Theory]
	[InlineData("www", "A", "192.0.2.1", "www 3600 IN A 192.0.2.1")]
	[InlineData("www", "AAAA", "2001:DB8:0:0::1", "www 3600 IN AAAA 2001:db8::1")]
	[InlineData("www", "CNAME", "example.net.", "www 3600 IN CNAME example.net.")]
	[InlineData("@", "MX", "10 mail.example.com.", "@ 3600 IN MX 10 mail.example.com.")]
	[InlineData("@", "TXT", "\"v=spf1 -all\"", "@ 3600 IN TXT \"v=spf1 -all\"")]
	[InlineData("_sip._tcp", "SRV", "10 60 5060 sip.example.com.",
		"_sip._tcp 3600 IN SRV 10 60 5060 sip.example.com.")]
	[InlineData("@", "CAA", "0 issue letsencrypt.org", "@ 3600 IN CAA 0 issue \"letsencrypt.org\"")]
	[InlineData("sub", "NS", "ns1.example.net.", "sub 3600 IN NS ns1.example.net.")]
	[InlineData("_443._tcp", "TLSA", "3 1 1 abcdef", "_443._tcp 3600 IN TLSA 3 1 1 abcdef")]
	public void ZoneFile_With_One_Record_Of_Each_Type(string name, string type, string data, string expected)
	{
		// Act & Assert
		Assert.Equal(Lf(Header) + expected + "\n", ZoneFile.Render(With(Rec(1, name, type, data))));
	}

	[Fact]
	public void ZoneFile_Does_Not_Depend_On_The_Order_Of_Records()
	{
		// Arrange
		Record[] records =
		[
			Rec(1, "www", "A", "192.0.2.2"),
			Rec(2, "www", "A", "192.0.2.1"),
			Rec(3, "www", "TXT", "x"),
			Rec(4, "*", "A", "192.0.2.3"),
			Rec(5, "@", "A", "192.0.2.4"),
			Rec(6, "_dmarc", "TXT", "x"),
			Rec(7, "a-b", "A", "192.0.2.5"),
			Rec(8, "ab", "A", "192.0.2.6"),
		];
		var expected = Lf(Header) + Lf("""
            * 3600 IN A 192.0.2.3
            @ 3600 IN A 192.0.2.4
            _dmarc 3600 IN TXT "x"
            a-b 3600 IN A 192.0.2.5
            ab 3600 IN A 192.0.2.6
            www 3600 IN A 192.0.2.1
            www 3600 IN A 192.0.2.2
            www 3600 IN TXT "x"

            """);

		// Act & Assert
		Assert.Equal(expected, ZoneFile.Render(With(records)));
		Assert.Equal(expected, ZoneFile.Render(With([.. records.Reverse()])));
	}

	[Fact]
	public void ZonesConf_Has_A_Block_Per_Zone_In_Name_Order()
	{
		// Arrange
		Zone[] zones =
		[
			With(),
			With() with { Name = Name("another.example"), Providers = [Use(FreeDns)], Dnssec = DnssecState.Secure },
		];

		// Act
		var result = ZonesConf.Render(zones, new("/var/lib/rivendell/bind"));

		// Assert
		Assert.Equal(
			Lf("""
                key "1984-xfr" { algorithm hmac-sha256; secret "c2VjcmV0c2VjcmV0"; };

                key "hetzner-xfr" { algorithm hmac-sha256; secret "c2VjcmV0c2VjcmV0"; };

                zone "another.example" {
                    type primary;
                    file "/var/lib/rivendell/bind/zones/another.example.db";
                    inline-signing yes;
                    dnssec-policy "rivendell";
                    allow-transfer { key "1984-xfr"; };
                    also-notify { 93.95.224.6 key "1984-xfr"; };
                };

                zone "example.com" {
                    type primary;
                    file "/var/lib/rivendell/bind/zones/example.com.db";
                    inline-signing yes;
                    dnssec-policy none;
                    allow-transfer { key "hetzner-xfr"; key "1984-xfr"; };
                    also-notify { 213.239.242.238 key "hetzner-xfr"; 213.133.100.103 key "hetzner-xfr"; 93.95.224.6 key "1984-xfr"; };
                };

                """),
			result);
	}

	[Theory]
	[InlineData(DnssecState.Off, "none")]
	[InlineData(DnssecState.Signing, "\"rivendell\"")]
	[InlineData(DnssecState.AwaitingDs, "\"rivendell\"")]
	[InlineData(DnssecState.Secure, "\"rivendell\"")]
	[InlineData(DnssecState.Unsigning, "insecure")] // straight to 'none' would make the zone bogus
	public void ZonesConf_Policy_Follows_The_Dnssec_State(DnssecState state, string policy)
	{
		// Act
		var result = ZonesConf.Render([With() with { Dnssec = state }], new("/bind"));

		// Assert
		Assert.Contains($"dnssec-policy {policy};\n", result);
	}

	[Fact]
	public void ZonesConf_Needs_Only_A_Key_To_Allow_Transfers()
	{
		// Arrange
		var zone = With() with { Providers = [Use(FreeDns with { TransferIps = [], NotifyIps = [] })] };

		// Act
		var result = ZonesConf.Render([zone], new("/bind"));

		// Assert
		Assert.Contains("allow-transfer { key \"1984-xfr\"; };\n", result);
		Assert.Contains("also-notify {  };\n", result);
	}

	[Fact]
	public void Two_Zones_At_One_Provider_Each_Use_Only_Their_Own_Key()
	{
		// Arrange
		Zone[] zones =
		[
			With() with { Providers = [Use(FreeDns, "com-key", "YQ==")] },
			With() with { Name = Name("example.org"), Providers = [Use(FreeDns, "org-key", "Yg==")] },
		];

		// Act
		var result = ZonesConf.Render(zones, new("/bind"));

		// Assert
		var blocks = result.Split("zone \"");
		Assert.Contains("key \"com-key\" { algorithm hmac-sha256; secret \"YQ==\"; };\n", blocks[0]);
		Assert.Contains("key \"org-key\" { algorithm hmac-sha256; secret \"Yg==\"; };\n", blocks[0]);
		Assert.Contains("allow-transfer { key \"com-key\"; };", blocks[1]);
		Assert.Contains("also-notify { 93.95.224.6 key \"com-key\"; };", blocks[1]);
		Assert.DoesNotContain("org-key", blocks[1]);
		Assert.Contains("allow-transfer { key \"org-key\"; };", blocks[2]);
		Assert.DoesNotContain("com-key", blocks[2]);
	}

	// whoever controls the relay can forge an address, so a transfer depends on one alone only if that was chosen (#41)
	[Fact]
	public void A_Provider_Without_A_Key_Can_Not_Copy_The_Zone()
	{
		// Act
		var result = ZonesConf.Render([With() with { Providers = [new(FreeDns, TsigKey.NotMade)] }], new("/bind"));

		// Assert
		Assert.Contains("allow-transfer {  };\n", result);
		Assert.Contains("also-notify {  };\n", result);
	}

	// even a key left over from when it supported TSIG must not be asked for (#215)
	[Theory]
	[InlineData("")]
	[InlineData("old-key")]
	public void A_Provider_That_Does_Not_Support_TSIG_Is_Let_In_And_Notified_By_Address(string key)
	{
		// Arrange
		var provider = FreeDns with
		{
			SupportsTsig = false,
			TransferIps = [IPAddress.Parse("192.0.2.1"), IPAddress.Parse("192.0.2.2")],
			NotifyIps = [IPAddress.Parse("192.0.2.3")],
		};
		var chosen = key.Length > 0 ? Use(provider, key) : new(provider, TsigKey.NotMade);

		// Act
		var result = ZonesConf.Render([With() with { Providers = [Use(Hetzner), chosen] }], new("/bind"));

		// Assert
		Assert.Contains("allow-transfer { key \"hetzner-xfr\"; 192.0.2.1; 192.0.2.2; };\n", result);
		Assert.Contains("213.133.100.103 key \"hetzner-xfr\"; 192.0.2.3; };\n", result);
		Assert.DoesNotContain("old-key", result);
		Assert.DoesNotContain("has no secret", result);
	}

	// BIND refuses the whole configuration if it names a key that isn't defined, and then every later change too (#69)
	[Fact]
	public void A_Key_With_No_Secret_Is_Not_Named()
	{
		// Act
		var result = ZonesConf.Render(
			[With() with { Providers = [Use(Hetzner), new(FreeDns, new("lost-key", M.None))] }], new("/bind"));

		// Assert
		Assert.Contains("allow-transfer { key \"hetzner-xfr\"; };", result);
		Assert.DoesNotContain("key \"lost-key\"", result);
		Assert.StartsWith("// example.com has no secret for its key lost-key\n", result, StringComparison.Ordinal);
	}

	// Zones never share a key, but an upgrade can leave two that did. BIND ignores case in key names, so it would refuse
	// the second as a duplicate (#41). One with another secret is kept, so that it does
	[Theory]
	[InlineData("YQ==", 1)]
	[InlineData("Yg==", 2)]
	public void A_Key_That_Two_Zones_Share_Is_Defined_Once(string secret, int count)
	{
		// Arrange
		Zone[] zones =
		[
			With() with { Providers = [Use(Hetzner, "shared", "YQ==")] },
			With() with { Name = Name("example.org"), Providers = [Use(Hetzner, "SHARED", secret)] },
		];

		// Act
		var result = ZonesConf.Render(zones, new("/bind"));

		// Assert
		Assert.Equal(count, result.Split('\n').Count(x => x.StartsWith("key ", StringComparison.Ordinal)));
	}

	// BIND at home listens on IPv4 only, so an IPv6 nameserver is notified only if someone asks for it (#67)
	[Theory]
	[InlineData("", "192.0.2.1 key \"1984-xfr\";")]
	[InlineData("192.0.2.9", "192.0.2.9 key \"1984-xfr\";")]
	[InlineData("2001:db8::9", "2001:db8::9 key \"1984-xfr\";")]
	public void Nameservers_Are_Notified_If_There_Are_No_Other_Addresses(string notify, string expected)
	{
		// Arrange
		var provider = FreeDns with
		{
			NsAddresses = [IPAddress.Parse("192.0.2.1"), IPAddress.Parse("2001:db8::1")],
			NotifyIps = notify.Length > 0 ? [IPAddress.Parse(notify)] : [],
		};

		// Act
		var result = ZonesConf.Render([With() with { Providers = [Use(provider)] }], new("/bind"));

		// Assert
		Assert.Contains($"also-notify {{ {expected} }};\n", result);
	}

	[Fact]
	public void RenderCheck_Defines_The_Policy_And_Includes_The_File()
	{
		// Act
		var result = ZonesConf.RenderCheck("/bind/zones.conf.tmp");

		// Assert
		Assert.Equal(
			Lf("""
                dnssec-policy "rivendell" { keys { csk lifetime unlimited algorithm ecdsap256sha256; }; };
                include "/bind/zones.conf.tmp";

                """),
			result);
	}
}

// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;

namespace Rivendell.Domain.Tests;

public class RDataTextTests
{
	public static TheoryData<string, string, RData> Canonical =>
		new()
		{
			{ "A", "192.0.2.1", new A(IPAddress.Parse("192.0.2.1")) },
			{ "AAAA", "2001:db8::1", new Aaaa(IPAddress.Parse("2001:db8::1")) },
			{ "CNAME", "www.example.net.", new Cname(Zones.Name("www.example.net")) },
			{ "MX", "10 mail.example.com.", new Mx(10, Zones.Name("mail.example.com")) },
			{ "MX", "0 .", new Mx(0, DomainName.Root) },
			{ "NS", "ns1.example.net.", new Ns(Zones.Name("ns1.example.net")) },
			{ "SRV", "10 60 5060 sip.example.com.", new Srv(10, 60, 5060, Zones.Name("sip.example.com")) },
			{ "TXT", "\"v=spf1 -all\"", new Txt("v=spf1 -all") },
			{ "TXT", "\"\"", new Txt("") },
			{ "TXT", """
                "say \"hi\" \\ bye; (ok)"
                """, new Txt("""say "hi" \ bye; (ok)""") },
			{ "TXT", "\"caf\\195\\169\"", new Txt("café") },
			{ "TXT", "\"a\\009b\\010c\"", new Txt("a\tb\nc") },
			{ "CAA", "0 issue \"letsencrypt.org\"", new Caa(0, "issue", "letsencrypt.org") },
			{ "CAA", "128 iodef \"mailto:a@example.com\"", new Caa(128, "iodef", "mailto:a@example.com") },
			{ "CAA", "0 contactemail \"a@example.com\"", new Raw("CAA", "0 contactemail \"a@example.com\"") },
			{ "TLSA", "3 1 1 abcdef", new Raw("TLSA", "3 1 1 abcdef") },
			{ "HTTPS", "1 . alpn=\"h2,h3\"", new Raw("HTTPS", "1 . alpn=\"h2,h3\"") },
			{ "TYPE65280", "\\# 1 00", new Raw("TYPE65280", "\\# 1 00") },
		};

	[Theory]
	[MemberData(nameof(Canonical), DisableDiscoveryEnumeration = true)]
	public void Parse_And_Render_Round_Trip(string type, string text, RData data)
	{
		// Act & Assert
		Assert.Equal(data, RDataText.Parse(type, text).AssertOk());
		Assert.Equal(text, RDataText.Render(data));
		Assert.Equal(type, RDataText.TypeOf(data));
	}

	[Theory]
	[InlineData(255, 1)]
	[InlineData(256, 2)]
	[InlineData(700, 3)]
	public void Txt_Is_Split_Into_Strings_Of_255_Octets(int length, int strings)
	{
		// Arrange
		var data = new Txt(new string('x', length));

		// Act
		var text = RDataText.Render(data);

		// Assert
		Assert.Equal(strings, text.Split(' ').Length);
		Assert.All(text.Split(' '), s => Assert.InRange(s.Trim('"').Length, 1, 255));
		Assert.Equal(data, RDataText.Parse("TXT", text).AssertOk());
	}

	[Fact]
	public void Txt_Split_Inside_A_Character_Still_Round_Trips()
	{
		// Arrange
		var data = new Txt(new string('x', 254) + "é"); // two octets, either side of the split

		// Act
		var result = RDataText.Parse("TXT", RDataText.Render(data));

		// Assert
		Assert.Equal(data, result.AssertOk());
	}

	[Theory]
	[InlineData("txt", "one two", "onetwo")]
	[InlineData("TXT", "\"one\"\"two\"", "onetwo")]
	[InlineData("TXT", "  \"a b\"\t\"c\" ", "a bc")]
	[InlineData("TXT", "a\\;b", "a;b")]
	public void Parse_Accepts_Other_Ways_To_Write_Txt(string type, string text, string expected)
	{
		// Act & Assert
		Assert.Equal(new Txt(expected), RDataText.Parse(type, text).AssertOk());
	}

	[Theory]
	[InlineData("A", "")]
	[InlineData("A", "1")]
	[InlineData("A", "010.0.0.1")] // .NET reads this as octal
	[InlineData("A", "2001:db8::1")]
	[InlineData("A", "192.0.2.1 192.0.2.2")]
	[InlineData("AAAA", "192.0.2.1")]
	[InlineData("AAAA", "fe80::1%3")]
	[InlineData("AAAA", "[2001:db8::1]")]
	[InlineData("CNAME", "www")] // no trailing dot
	[InlineData("CNAME", "www.example.com")]
	[InlineData("CNAME", "a\\.b.example.com.")]
	[InlineData("MX", "mail.example.com.")]
	[InlineData("MX", "-1 mail.example.com.")]
	[InlineData("MX", "65536 mail.example.com.")]
	[InlineData("MX", "10 192.0.2.1.")]
	[InlineData("SRV", "1 2 sip.example.com.")]
	[InlineData("TXT", "")]
	[InlineData("TXT", "\"open")]
	[InlineData("TXT", "\"bad \\256\"")]
	[InlineData("TXT", "\"bad \\25\"")]
	[InlineData("TXT", "bad\\")]
	[InlineData("TXT", "\"\\255\"")] // not UTF-8
	[InlineData("CAA", "1 issue \"letsencrypt.org\"")]
	[InlineData("CAA", "0 issue")]
	[InlineData("SOA", "a. b. 1 2 3 4 5")]
	[InlineData("TLSA", "")]
	[InlineData("TLSA", "3 1 1 ab\\ ")] // the escaped space would be trimmed, leaving a bare backslash
	[InlineData("3600", "x")]
	[InlineData("$INCLUDE", "/etc/passwd")]
	[InlineData("", "x")]
	public void Parse_Rejects(string type, string text)
	{
		// Act & Assert
		RDataText.Parse(type, text).AssertFailure().AssertKind(FailureKind.Invalid);
	}

	// hosts give a server a whole /64, and `ip addr` puts the size after the server's own address (#267)
	[Theory]
	[InlineData("AAAA", "2001:db8:1:2::/64", "64")]
	[InlineData("AAAA", "2001:db8:1:2::1/64", "64")]
	[InlineData("AAAA", "2001:db8::1/128", "128")]
	[InlineData("A", "192.0.2.0/24", "24")]
	[InlineData("A", "192.0.2.1/32", "32")]
	public void Parse_Says_When_An_Address_Is_A_Network(string type, string text, string size)
	{
		// Act
		var failure = RDataText.Parse(type, text).AssertFailure();

		// Assert
		failure.AssertKind(FailureKind.Invalid);
		Assert.EndsWith(
			$"'{text}' covers a whole network. Enter one address from it, without the /{size}",
			failure.ToString());
	}

	[Theory]
	[InlineData("AAAA", "2001:db8::/129", "IPv6")]
	[InlineData("AAAA", "2001:db8::/", "IPv6")]
	[InlineData("AAAA", "2001:db8::/-1", "IPv6")]
	[InlineData("AAAA", "2001:db8::/64/64", "IPv6")]
	[InlineData("AAAA", "nonsense/64", "IPv6")]
	[InlineData("AAAA", "/64", "IPv6")]
	[InlineData("AAAA", "192.0.2.0/24", "IPv6")]
	[InlineData("A", "192.0.2.0/33", "IPv4")]
	[InlineData("A", "010.0.0.0/8", "IPv4")]
	[InlineData("A", "2001:db8::/64", "IPv4")]
	public void Parse_Says_When_Text_Is_Not_An_Address(string type, string text, string family)
	{
		// Act
		var failure = RDataText.Parse(type, text).AssertFailure();

		// Assert
		failure.AssertKind(FailureKind.Invalid);
		Assert.EndsWith($"'{text}' is not an {family} address", failure.ToString());
	}

	// BIND reads these as the real types, so they would get round the rules for those types
	[Theory]
	[InlineData("TYPE1")]
	[InlineData("TYPE2")]
	[InlineData("type5")]
	[InlineData("TYPE6")]
	[InlineData("TYPE0015")]
	[InlineData("TYPE48")]
	[InlineData("TYPE257")]
	public void Parse_Rejects_The_Number_Of_A_Type_With_Rules(string type)
	{
		// Act & Assert
		RDataText.Parse(type, "\\# 3 016100").AssertFailure().AssertKind(FailureKind.Invalid);
	}

	// an imported key or signature from an old host would be served, and trusted, beside BIND's own
	[Theory]
	[InlineData("DNSKEY")]
	[InlineData("RRSIG")]
	[InlineData("NSEC")]
	[InlineData("NSEC3")]
	[InlineData("NSEC3PARAM")]
	[InlineData("CDS")]
	[InlineData("CDNSKEY")]
	public void Parse_Rejects_Types_That_Bind_Generates_When_Signing(string type)
	{
		// Act & Assert
		RDataText.Parse(type, "1 2 3 abcdef").AssertFailure().AssertKind(FailureKind.Invalid);
	}

	[Theory]
	[InlineData("3 1 1 ab\n@ IN NS evil.example.")]
	[InlineData("3 1 1\rab")]
	[InlineData("3 1 1 ( ab")]
	[InlineData("3 1 1 ab ; comment")]
	[InlineData("3 1 1 \"ab")]
	[InlineData("3 1 1 ab\\\n")]
	public void Parse_Rejects_Raw_Text_That_Could_Change_Other_Lines(string text)
	{
		// Act & Assert
		RDataText.Parse("TLSA", text).AssertFailure().AssertKind(FailureKind.Invalid);
	}
}

// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Domain.Tests;

public class ZoneRulesTests
{
	private static void AssertErrors(Zone zone, params (long Id, string Field)[] expected) =>
		Assert.Equal(expected, ZoneRules.Validate(zone).Errors.Select(Summary));

	private static void AssertWarnings(Zone zone, params (long Id, string Field)[] expected)
	{
		AssertErrors(zone);
		Assert.Equal(expected, ZoneRules.Validate(zone).Warnings.Select(Summary));
	}

	// 0 stands for a problem with the whole zone
	private static (long, string) Summary(Problem problem) =>
		(problem.RecordId.UnwrapOr(0), problem.Field);

	[Fact]
	public void A_Valid_Zone_Has_No_Problems()
	{
		AssertWarnings(With(
			Rec(1, "@", "A", "192.0.2.1"),
			Rec(2, "@", "A", "192.0.2.2"),
			Rec(3, "@", "MX", "10 mail.example.com."),
			Rec(4, "mail", "A", "192.0.2.3"),
			Rec(5, "www", "CNAME", "example.com."),
			Rec(6, "*.dev", "AAAA", "2001:db8::1", ttl: 300),
			Rec(7, "_443._tcp", "TLSA", "3 1 1 abcdef")));
	}

	[Fact]
	public void Every_Error_Is_Reported()
	{
		AssertErrors(
			With(Rec(1, "@", "CNAME", "example.net.", ttl: 61), Rec(2, "@", "NS", "ns1.example.net.")),
			(1, ProblemField.Ttl),
			(1, ProblemField.Name),
			(2, ProblemField.Name),
			(1, ProblemField.Name),
			(2, ProblemField.Name));
	}

	[Fact]
	public void Needs_A_Provider_With_A_Nameserver()
	{
		AssertErrors(With() with { Providers = [] }, (0, ProblemField.Providers));
		AssertErrors(With() with { Providers = [Use(Hetzner with { NsNames = [] })] }, (0, ProblemField.Providers));
	}

	[Fact]
	public void Needs_A_Nameserver_That_Is_Not_Left_Out()
	{
		var some = Use(Hetzner) with { Omitted = Hetzner.NsNames[..1] };
		var none = Use(Hetzner) with { Omitted = Hetzner.NsNames };

		AssertErrors(With() with { Providers = [some] });
		AssertErrors(With() with { Providers = [none, Use(FreeDns)] });
		AssertErrors(With() with { Providers = [none] }, (0, ProblemField.Nameservers));
	}

	[Theory]
	[InlineData("a\"; }; include \"/etc/passwd")] // must be safe in zones.conf
	[InlineData("RNDC-key")] // named.conf defines it, and BIND ignores case
	public void A_Tsig_Key_Name_That_Bind_Can_Not_Use_Is_Refused(string name)
	{
		AssertErrors(With() with { Providers = [Use(Hetzner, name)] }, (0, ProblemField.Providers));
	}

	// two entries for Hetzner, which always sets the same name for a zone
	[Fact]
	public void Two_Providers_Can_Not_Have_Different_Keys_With_One_Name()
	{
		var other = Hetzner with { Id = 3, Name = "Hetzner again" };

		AssertErrors(
			With() with { Providers = [Use(Hetzner, "a", "YQ=="), Use(other, "A", "Yg==")] },
			(0, ProblemField.Providers));
		AssertErrors(With() with { Providers = [Use(Hetzner, "a", "YQ=="), Use(other, "a", "YQ==")] });
	}

	// an import is checked before its keys are made, even if it has several providers
	[Fact]
	public void A_Key_That_Is_Not_Made_Yet_Is_Not_A_Problem()
	{
		AssertErrors(With() with { Providers = [new(Hetzner, TsigKey.NotMade), new(FreeDns, TsigKey.NotMade)] });
		AssertErrors(With() with { Providers = [new(Hetzner, new("", "YQ=="))] }, (0, ProblemField.Providers));
	}

	[Fact]
	public void Ttl_Must_Be_One_Of_The_Listed_Values()
	{
		// 1984's own choices, plus 60
		Assert.Equal([60, 120, 300, 900, 1800, 3600, 10800, 21600, 86400], RecordTtl.Allowed);
		Assert.All(RecordTtl.Allowed, ttl => AssertErrors(With(Rec(1, "www", "A", "192.0.2.1", ttl))));

		AssertErrors(With(Rec(1, "www", "A", "192.0.2.1", ttl: 600)), (1, ProblemField.Ttl));
		AssertErrors(With(Rec(1, "www", "A", "192.0.2.1", ttl: 0)), (1, ProblemField.Ttl));
		AssertErrors(With() with { DefaultTtl = 600 }, (0, ProblemField.DefaultTtl));
	}

	[Fact]
	public void Name_Must_Fit_With_The_Zone_Name()
	{
		// Arrange
		var label = new string('a', 48);
		var longest = string.Join('.', Enumerable.Repeat(label, 4)) + "." + new string('b', 45); // 241 + 12

		// Act & Assert
		AssertErrors(With(Rec(1, longest, "A", "192.0.2.1")));
		AssertErrors(With(Rec(1, longest + "b", "A", "192.0.2.1")), (1, ProblemField.Name));
	}

	public static TheoryData<RData> Unparsable =>
		new()
		{
			new A(IPAddress.IPv6Loopback),
			new Aaaa(IPAddress.Loopback),
			new Caa(1, "issue", "letsencrypt.org"),
			new Caa(0, "issue \"x\" ; ", ""),
			new Raw("TLSA", "3 1 1 ab\n@ IN NS evil.example."),
			new Raw("A", "192.0.2.1"),
			new Raw("SOA", "a. b. 1 2 3 4 5"),
			new Txt("\ud800"),
		};

	[Theory]
	[MemberData(nameof(Unparsable), DisableDiscoveryEnumeration = true)]
	public void Data_Must_Survive_Being_Written_And_Read_Back(RData data)
	{
		// Arrange
		var record = Rec(1, "www", "A", "192.0.2.1") with { Data = data };

		// Act & Assert
		AssertErrors(With(record), (1, ProblemField.Data));
	}

	// named refuses to load the whole zone for any of these, though named-checkzone only warns by default
	[Theory]
	[InlineData("my_host", "A", "192.0.2.1", ProblemField.Name)]
	[InlineData("my_host", "AAAA", "2001:db8::1", ProblemField.Name)]
	[InlineData("-a", "A", "192.0.2.1", ProblemField.Name)]
	[InlineData("a-", "A", "192.0.2.1", ProblemField.Name)]
	[InlineData("*._x", "A", "192.0.2.1", ProblemField.Name)]
	[InlineData("_x", "MX", "10 mail.example.net.", ProblemField.Name)]
	[InlineData("@", "MX", "10 my_mail.example.net.", ProblemField.Data)]
	[InlineData("sub", "NS", "my_ns.example.net.", ProblemField.Data)]
	[InlineData("_s._tcp", "SRV", "1 1 1 my_host.example.net.", ProblemField.Data)]
	public void Hosts_Must_Have_Host_Names(string name, string type, string data, string field)
	{
		AssertErrors(With(Rec(1, name, type, data)), (1, field));
	}

	[Theory]
	[InlineData("*.dev", "A", "192.0.2.1")]
	[InlineData("_x", "TXT", "x")]
	[InlineData("_x", "CNAME", "_a.example.net.")]
	[InlineData("_x", "NS", "ns1.example.net.")]
	[InlineData("_s._tcp", "SRV", "0 0 0 .")]
	public void Other_Names_Can_Have_Underscores(string name, string type, string data)
	{
		AssertErrors(With(Rec(1, name, type, data)));
	}

	[Theory]
	[InlineData("my_ns.example.net")]
	[InlineData(".")] // BIND accepts this, so nothing else would catch it
	public void Provider_Nameservers_Must_Have_Host_Names(string nameserver)
	{
		AssertErrors(
			With() with { Providers = [Use(Hetzner with { NsNames = [Name(nameserver)] })] },
			(0, ProblemField.Providers));
	}

	[Fact]
	public void Zone_Cannot_Be_The_Root()
	{
		AssertErrors(With() with { Name = DomainName.Root }, (0, ProblemField.Name));
	}

	// BIND's tools would read the name as their options (#156)
	[Theory]
	[InlineData("-example.com")]
	[InlineData("-EXAMPLE.com.")]
	[InlineData("--example.com")]
	[InlineData("-a-.example.com")]
	[InlineData("-")]
	public void Zone_Name_Cannot_Start_With_A_Hyphen(string name)
	{
		AssertErrors(With() with { Name = Name(name) }, (0, ProblemField.Name));
	}

	[Theory]
	[InlineData("ex-ample.com")]
	[InlineData("example-.com")]
	[InlineData("example.-com")]
	[InlineData("a.-b.example.com")]
	[InlineData("_example.com")]
	public void Zone_Name_Can_Have_A_Hyphen_Anywhere_But_The_Start(string name)
	{
		AssertErrors(With() with { Name = Name(name) });
	}

	[Theory]
	[InlineData(300u, 300u, 60u)]
	[InlineData(3600u, 600u, 86400u)]
	[InlineData(299u, 600u, 300u, ProblemField.Refresh)]
	[InlineData(0u, 600u, 300u, ProblemField.Refresh)]
	[InlineData(3600u, 299u, 300u, ProblemField.Retry)]
	[InlineData(3600u, 0u, 300u, ProblemField.Retry)]
	[InlineData(3600u, 600u, 59u, ProblemField.NegativeTtl)]
	[InlineData(3600u, 600u, 86401u, ProblemField.NegativeTtl)]
	[InlineData(0u, 0u, 0u, ProblemField.Refresh, ProblemField.Retry, ProblemField.NegativeTtl)]
	public void Soa_Timers_Must_Be_Within_Limits(uint refresh, uint retry, uint minimum, params string[] wrong)
	{
		// Arrange
		var zone = With();

		// Act & Assert
		AssertErrors(
			zone with { Soa = zone.Soa with { Refresh = refresh, Retry = retry, Minimum = minimum } },
			[.. wrong.Select(x => (0, x))]);
	}

	// the first label is the part before the @ of an email address, so it can be anything
	[Theory]
	[InlineData("host_master.example.com", true)]
	[InlineData("hostmaster.my_host.example.com", false)]
	[InlineData("hostmaster.-a.example.com", false)]
	[InlineData(".", false)]
	public void Soa_Contact_Must_Be_At_A_Host(string rname, bool valid)
	{
		// Arrange
		var zone = With();

		// Act & Assert
		AssertErrors(
			zone with { Soa = zone.Soa with { Rname = Name(rname) } },
			valid ? [] : [(0, ProblemField.Contact)]);
	}

	[Theory]
	[InlineData(4200u, false)] // refresh + retry: one failed check would be enough to stop serving
	[InlineData(4201u, true)]
	[InlineData(2592000u, true)] // 30 days, when BIND renews signatures
	[InlineData(2592001u, false)]
	public void Soa_Expire_Must_Outlast_A_Retry_But_Not_The_Signatures(uint expire, bool valid)
	{
		// Arrange
		var zone = With();

		// Act & Assert
		AssertErrors(
			zone with { Soa = zone.Soa with { Expire = expire } },
			valid ? [] : [(0, ProblemField.Expire)]);
	}

	[Fact]
	public void A_Provider_Can_Be_Checked_Before_Any_Zone_Uses_It()
	{
		// Arrange
		var provider = Hetzner with { NsNames = [Name("my_host.example.net")] };

		// Act
		var valid = ZoneRules.ValidateProvider(Hetzner);
		var wrong = ZoneRules.ValidateProvider(provider);

		// Assert
		Assert.Empty(valid);
		Assert.Equal([ProblemField.Nameservers], wrong.Select(x => x.Field));
	}

	[Fact]
	public void Only_Addresses_Can_Use_Ddns()
	{
		AssertErrors(With(Rec(1, "www", "A", "192.0.2.1", ttl: 300) with { Ddns = "home" }));
		AssertErrors(With(Rec(1, "www", "AAAA", "2001:db8::1", ttl: 300) with { Ddns = "home" }));
		AssertErrors(With(Rec(1, "www", "TXT", "x") with { Ddns = "home" }), (1, ProblemField.Ddns));
	}

	// they could become duplicates, and then no DDNS record in the zone could be updated
	[Theory]
	[InlineData(true)]
	[InlineData(false)] // its address could be the one that home has, or gets later
	public void An_A_Record_With_Ddns_Must_Be_The_Only_One_At_Its_Name(bool both) =>
		AssertErrors(
			With(
				Rec(1, "www", "A", "192.0.2.1") with { Ddns = "home" },
				Rec(2, "www", "A", "192.0.2.2") with { Ddns = both ? "home" : M.None },
				Rec(3, "www", "AAAA", "2001:db8::1", ttl: 300),
				Rec(4, "home", "A", "192.0.2.1") with { Ddns = "home" },
				Rec(5, "fixed", "A", "192.0.2.1"),
				Rec(6, "fixed", "A", "192.0.2.2")),
			(1, ProblemField.Ddns),
			(2, ProblemField.Ddns));

	[Fact]
	public void Apex_Ns_Comes_From_Providers()
	{
		AssertErrors(With(Rec(1, "@", "NS", "ns1.example.net.")), (1, ProblemField.Name));
		AssertErrors(With(Rec(1, "sub", "NS", "ns1.example.net.")));
	}

	[Fact]
	public void Cname_Is_Not_Allowed_At_The_Apex()
	{
		AssertErrors(With(Rec(1, "@", "CNAME", "example.net.")), (1, ProblemField.Name));
	}

	[Theory]
	[InlineData("A", "192.0.2.1")]
	[InlineData("CNAME", "example.org.")]
	[InlineData("TLSA", "3 1 1 abcdef")]
	public void Cname_Must_Be_Alone_At_Its_Name(string type, string data)
	{
		AssertErrors(
			With(Rec(1, "www", "CNAME", "example.net."), Rec(2, "www", type, data)),
			(1, ProblemField.Name),
			(2, ProblemField.Name));
	}

	[Theory]
	[InlineData("CNAME")]
	[InlineData("NS")]
	public void Cname_And_Ns_Targets_Must_Be_Names(string type)
	{
		AssertErrors(With(Rec(1, "www", type, ".")), (1, ProblemField.Data));
	}

	[Fact]
	public void Null_Mx_Must_Be_The_Only_Mx()
	{
		AssertWarnings(With(Rec(1, "@", "MX", "0 .")));
		AssertErrors(With(Rec(1, "@", "MX", "10 .")), (1, ProblemField.Data));
		AssertErrors(
			With(Rec(1, "@", "MX", "0 ."), Rec(2, "@", "MX", "10 mail.example.net.")),
			(1, ProblemField.Data));
	}

	[Fact]
	public void Records_Of_The_Same_Name_And_Type_Share_A_Ttl()
	{
		// Arrange
		var first = Rec(1, "www", "A", "192.0.2.1", ttl: 300);

		// Act & Assert
		AssertErrors(
			With(first, Rec(2, "www", "A", "192.0.2.2")),
			(1, ProblemField.Ttl),
			(2, ProblemField.Ttl));
		AssertErrors(With(first, Rec(2, "www", "AAAA", "2001:db8::1")));
		AssertErrors(With(first, Rec(2, "api", "A", "192.0.2.2")));
	}

	[Fact]
	public void Duplicates_Are_Rejected()
	{
		AssertErrors(
			With(Rec(1, "www", "AAAA", "2001:db8::1"), Rec(2, "WWW", "aaaa", "2001:DB8:0::1")),
			(2, ProblemField.Data));
	}

	[Theory]
	[InlineData("MX", "10 alias.example.com.")]
	[InlineData("SRV", "1 1 80 alias.example.com.")]
	[InlineData("NS", "alias.example.com.")]
	public void Targets_That_Are_Cnames_Give_A_Warning(string type, string data)
	{
		AssertWarnings(
			With(Rec(1, "alias", "CNAME", "example.net."), Rec(2, "sub", type, data)),
			(2, ProblemField.Data));
	}

	[Fact]
	public void Delegation_Without_Glue_Gives_A_Warning()
	{
		// Arrange
		var delegation = Rec(1, "sub", "NS", "ns1.sub.example.com.");

		// Act & Assert
		AssertWarnings(With(delegation), (1, ProblemField.Data));
		AssertWarnings(With(delegation, Rec(2, "ns1.sub", "AAAA", "2001:db8::1")));
		AssertWarnings(With(Rec(1, "sub", "NS", "ns1.notsub.example.com.")));
	}
}

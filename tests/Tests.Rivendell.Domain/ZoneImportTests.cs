// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Domain.Tests;

/// <summary>
/// Reading what <c>named-compilezone</c> makes of another server's zone.
/// </summary>
public class ZoneImportTests
{
	private const string Soa =
		"example.com.\t\t\t\t      3600 IN SOA\tns0.1984.is. hostmaster.1984.is. 2021091238 3600 1800 1209600 3600\n";

	[Fact]
	public void A_Zone_From_FreeDns_Keeps_Every_Record_But_Its_Soa_And_Nameservers()
	{
		// Act
		var result = ZoneImport.Parse(ExampleCom, FreeDnsAxfr).AssertOk();

		// Assert
		Assert.Equal(2021091238u, result.Serial);
		Assert.Equal(14, result.Records.Length);
		Assert.Equal("selector1-example-com._domainkey.tenant.example.net.", Data(result, "selector1._domainkey"));
		Assert.Equal("\"v=DMARC1; p=none; pct=100\"", Data(result, "_dmarc"));
		Assert.Equal(86400u, result.Records.Single(x => x.Name.Value == "*").Ttl);
		Assert.Equal(2, result.Notes.Length);
		Assert.Contains("2021091238", result.Notes[0]);
		Assert.EndsWith(
			": ns0.1984.is., ns1.1984.is., ns1.1984hosting.com., ns2.1984.is., ns2.1984hosting.com.", result.Notes[1]);
		Assert.Empty(result.Found.Errors);
		Assert.Empty(result.Found.Warnings);

		var found = ZoneRules.Validate(With([.. result.Records]));
		Assert.Empty(found.Errors);
		Assert.Empty(found.Warnings);
	}

	[Theory]
	[InlineData("sub", "NS", "ns1.example.org.")]
	[InlineData("_443._tcp", "TLSA", "3 1 1 0C72AC70B745AC19998811B131D662C9AC69DBDBE7CB23E5B514B566 64C5D3D6")]
	[InlineData("host", "SSHFP", "4 2 123456789ABCDEF67890123456789ABCDEF67890123456789ABCDEF1 23456789")]
	[InlineData("odd", "TYPE65280", "\\# 2 ABCD")]
	public void A_Type_That_Can_Not_Be_Edited_Is_Kept(string name, string type, string data)
	{
		// Act
		var result = Parse($"{name}.example.com.\t\t      3600 IN {type}\t{data}");

		// Assert
		var record = Assert.Single(result.Records);
		Assert.Equal(name, record.Name.Value);
		Assert.Equal((type, data), (RDataText.TypeOf(record.Data), RDataText.Render(record.Data)));
		Assert.Empty(ZoneRules.Validate(With(record)).Errors);
	}

	// TYPE65534 is where BIND keeps track of signing, and the comment is one that named-compilezone adds
	[Fact]
	public void What_Signing_Added_Is_Left_Out_With_One_Note()
	{
		// Act
		var result = Parse(
			"""
			example.com.	3600 IN RRSIG	SOA 13 2 3600 20270102145214 20261219135214 63241 example.com. ayTQ==
			; resign=20270102145214
			example.com.	3600 IN DNSKEY	257 3 13 UZ/Z7sy+jnnr8QuL+gcX8BwDLNAIjp7KkQ4a95Q26R63xz+yDSBqDvux
			example.com.	3600 IN NSEC3PARAM 1 0 0 -
			example.com.	0	IN TYPE65534	\# 5 0DF7090001
			www.example.com.	900 IN A		192.0.2.1
			www.example.com.	900 IN RRSIG	A 13 3 900 20270102035644 20261219135214 63241 example.com. goBr==
			139ABRDCFNREAQ72M4IJOSK6D7NBROUR.example.com. 3600 IN NSEC3	1 0 0 - 5P7IDHU9MGA2AJTIFLJHIKELV8B0HERM TXT
			""");

		// Assert
		Assert.Equal("www", Assert.Single(result.Records).Name.Value);
		Assert.Empty(result.Found.Errors);
		Assert.Contains("(RRSIG, DNSKEY, NSEC3PARAM, TYPE65534, NSEC3)", Assert.Single(result.Notes.Skip(1)));
	}

	[Theory]
	[InlineData(0, 60)]
	[InlineData(59, 60)]
	[InlineData(700, 300)]
	[InlineData(7200, 3600)]
	[InlineData(604800, 86400)]
	public void A_Ttl_That_Can_Not_Be_Chosen_Is_Rounded_With_A_Warning(uint ttl, uint expected)
	{
		// Act
		var result = Parse($"www.example.com. {ttl} IN A 192.0.2.1");

		// Assert
		var record = Assert.Single(result.Records);
		var warning = Assert.Single(result.Found.Warnings);
		Assert.Equal(expected, record.Ttl);
		Assert.Equal((record.Id, ProblemField.Ttl), (warning.RecordId.AssertSome(), warning.Field));
		Assert.Contains($"was {ttl} seconds", warning.Message);
	}

	[Theory]
	[InlineData(1, 10, 0)]
	[InlineData(2, 10, 1)]
	[InlineData(2, 200, 0)] // too long for one string, so it had to be split
	public void Strings_That_Did_Not_Have_To_Be_Separate_Are_Joined_With_A_Warning(
		int strings,
		int length,
		int warnings)
	{
		// Arrange
		var text = string.Join(' ', Enumerable.Repeat($"\"{new string('a', length)}\"", strings));

		// Act
		var result = Parse($"www.example.com. 900 IN TXT {text}");

		// Assert
		Assert.Equal(new Txt(new('a', strings * length)), Assert.Single(result.Records).Data);
		Assert.Equal(warnings, result.Found.Warnings.Length);
	}

	[Theory]
	[InlineData("a\\.b.example.com. 900 IN A 192.0.2.9")] // the name has an escaped dot
	[InlineData("bad.example.com. 900 IN TXT \"\\255\"")] // not UTF-8
	public void A_Record_That_Can_Not_Be_Read_Is_Named_And_The_Rest_Are_Kept(string line)
	{
		// Act
		var result = Parse($"{line}\nwww.example.com. 900 IN A 192.0.2.1");

		// Assert
		Assert.Equal("www", Assert.Single(result.Records).Name.Value);
		var error = Assert.Single(result.Found.Errors);
		Assert.Equal(ProblemField.Text, error.Field);
		Assert.Contains(line.Replace(" 900 IN", "", StringComparison.Ordinal), error.Message);
	}

	[Fact]
	public void New_Records_Have_Ids_That_No_Saved_Record_Has()
	{
		// Act
		var ids = ZoneImport.Parse(ExampleCom, FreeDnsAxfr).AssertOk().Records.Select(x => x.Id).ToImmutableArray();

		// Assert
		Assert.All(ids, x => Assert.True(x < 0)); // the store takes others for records that the zone already has
		Assert.Equal(ids.Length, ids.Distinct().Count());
	}

	[Fact]
	public void Without_A_Soa_There_Is_No_Serial_To_Follow()
	{
		// Act
		var result = ZoneImport.Parse(ExampleCom, "www.example.com. 900 IN A 192.0.2.1");

		// Assert
		result.AssertFailure().AssertKind(FailureKind.Invalid);
	}

	private static ImportedZone Parse(string records) =>
		ZoneImport.Parse(ExampleCom, Soa + records).AssertOk();

	private static string Data(ImportedZone zone, string name) =>
		RDataText.Render(zone.Records.Single(x => x.Name.Value == name).Data);
}

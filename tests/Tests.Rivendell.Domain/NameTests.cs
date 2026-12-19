// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Domain.Tests;

public class NameTests
{
	[Theory]
	[InlineData("example.com", "example.com.")]
	[InlineData("Example.COM.", "example.com.")]
	[InlineData(" _dmarc.example.com ", "_dmarc.example.com.")]
	[InlineData(".", ".")]
	public void DomainName_Parse_Normalises(string text, string expected)
	{
		// Act
		var result = DomainName.Parse(text);

		// Assert
		Assert.Equal(expected, result.AssertOk().Value);
	}

	[Theory]
	[InlineData("")]
	[InlineData("a..b")]
	[InlineData(".example.com")]
	[InlineData("example.com..")]
	[InlineData("exa mple.com")]
	[InlineData("*.example.com")]
	[InlineData("münchen.de")]
	[InlineData("\u212Aelvin.com")] // the Kelvin sign, which lower-cases to a plain 'k'
	[InlineData("192.0.2.1")]
	[InlineData("2001:db8::1")]
	[InlineData("a\nb.com")]
	public void DomainName_Parse_Rejects(string text)
	{
		// Act
		var result = DomainName.Parse(text);

		// Assert
		result.AssertFailure().AssertKind(FailureKind.Invalid);
	}

	[Fact]
	public void DomainName_Parse_Limits_Labels_To_63()
	{
		// Act & Assert
		DomainName.Parse(new string('a', 63) + ".com").AssertOk();
		DomainName.Parse(new string('a', 64) + ".com").AssertFailure();
	}

	[Fact]
	public void DomainName_Parse_Limits_Names_To_253()
	{
		// Arrange
		var longest = string.Join('.', Enumerable.Repeat(new string('a', 49), 5)) + ".com"; // 249 + 4

		// Act & Assert
		Assert.Equal(253, longest.Length);
		DomainName.Parse(longest + ".").AssertOk();
		DomainName.Parse("a" + longest).AssertFailure();
	}

	[Theory]
	[InlineData("mail", "mail.example.com.")]
	[InlineData("mail.example.com", "mail.example.com.")]
	[InlineData("mail.example.com.", "mail.example.com.")]
	[InlineData("mail.other.net", "mail.other.net.")]
	[InlineData("@", "example.com.")]
	[InlineData(".", ".")]
	public void DomainName_ParseTarget_Adds_The_Zone_Only_When_There_Is_No_Dot(string text, string expected)
	{
		// Act
		var result = DomainName.ParseTarget(text, Zones.ExampleCom);

		// Assert
		Assert.Equal(expected, result.AssertOk().Value);
	}

	[Theory]
	[InlineData("")]
	[InlineData("192.0.2.1")]
	[InlineData("2001:db8::1")]
	public void DomainName_ParseTarget_Rejects(string text)
	{
		// Act & Assert
		DomainName.ParseTarget(text, Zones.ExampleCom).AssertFailure();
	}

	[Theory]
	[InlineData("@", "@", "example.com.")]
	[InlineData("WWW", "www", "www.example.com.")]
	[InlineData("*", "*", "*.example.com.")]
	[InlineData("*.dev", "*.dev", "*.dev.example.com.")]
	[InlineData("_sip._tcp", "_sip._tcp", "_sip._tcp.example.com.")]
	[InlineData("10", "10", "10.example.com.")]
	public void OwnerName_Parse_And_In(string text, string relative, string absolute)
	{
		// Act
		var name = OwnerName.Parse(text).AssertOk();

		// Assert
		Assert.Equal(relative, name.Value);
		Assert.Equal(absolute, name.In(Zones.ExampleCom));
	}

	[Theory]
	[InlineData("")]
	[InlineData("www.")]
	[InlineData("dev.*")]
	[InlineData("a*")]
	[InlineData("*.*")]
	[InlineData("a b")]
	[InlineData("a;b")]
	[InlineData("$ORIGIN")]
	public void OwnerName_Parse_Rejects(string text)
	{
		// Act & Assert
		OwnerName.Parse(text).AssertFailure().AssertKind(FailureKind.Invalid);
	}

	[Theory]
	[InlineData("www", "www")]
	[InlineData(" WWW ", "www")]
	[InlineData("www.example.com", "www")]
	[InlineData("www.example.com.", "www")]
	[InlineData("a.b", "a.b")]
	[InlineData("*.example.com", "*")]
	[InlineData("notexample.com", "notexample.com")]
	[InlineData("", "@")]
	[InlineData("@", "@")]
	[InlineData("example.com", "@")]
	[InlineData("example.com.", "@")]
	public void ParseIn_Reads_A_Name_With_Or_Without_Its_Zone(string text, string expected)
	{
		// Act
		var result = OwnerName.ParseIn(text, ExampleCom);

		// Assert
		Assert.Equal(expected, result.AssertOk().Value);
	}

	[Theory]
	[InlineData("www.example.org.")]
	[InlineData("a b")]
	[InlineData(".")]
	[InlineData("..example.com")]
	public void ParseIn_Refuses_A_Name_That_Is_Not_In_The_Zone(string text)
	{
		// Act
		var result = OwnerName.ParseIn(text, ExampleCom);

		// Assert
		result.AssertFailure().AssertKind(FailureKind.Invalid);
	}
}

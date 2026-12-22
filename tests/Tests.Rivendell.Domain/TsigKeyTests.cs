// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Domain.Tests;

public class TsigKeyTests
{
	private static readonly Guid Id =
		Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

	[Theory]
	[InlineData(ProviderKind.Hetzner, "example.com", "example.com.192.0.2.1")]
	[InlineData(ProviderKind.Hetzner, "a.b.example.co.uk", "a.b.example.co.uk.192.0.2.1")]
	[InlineData(ProviderKind.HurricaneElectric, "example.com", "0f8fad5b-d9cb-469f-a165-70867728950e.example.com")]
	[InlineData(ProviderKind.Other, "a.example.com", "0f8fad5b-d9cb-469f-a165-70867728950e.a.example.com")]
	public void Each_Kind_Of_Provider_Has_Its_Own_Form_Of_Name(ProviderKind kind, string zone, string expected)
	{
		// Act
		var result = TsigKey.NameFor(kind, Name(zone), IPAddress.Parse("192.0.2.1"), Id);

		// Assert
		Assert.Equal(expected, result.AssertOk());
	}

	[Fact]
	public void Only_Hetzner_Needs_The_Address_Of_The_Remote()
	{
		// Act
		var hetzner = TsigKey.NameFor(ProviderKind.Hetzner, ExampleCom, M.None, Id);
		var other = TsigKey.NameFor(ProviderKind.Other, ExampleCom, M.None, Id);

		// Assert
		Assert.Contains("Rivendell__PrimaryAddress", hetzner.AssertFailure().ToString());
		other.AssertOk();
	}

	[Fact]
	public void The_Known_Providers_Are_Valid()
	{
		// Assert
		Assert.All(KnownProviders.All, x => Assert.Empty(ZoneRules.ValidateProvider(x)));
	}
}

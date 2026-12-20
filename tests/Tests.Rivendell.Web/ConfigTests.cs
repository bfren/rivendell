// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Microsoft.Extensions.Configuration;

namespace Rivendell.Web.Tests;

public class ConfigTests
{
	[Theory]
	[InlineData(null, "10.18.7.2:5353")]
	[InlineData("192.0.2.1:53", "192.0.2.1:53")]
	[InlineData("[2001:db8::1]:53", "[2001:db8::1]:53")]
	public void The_Home_Server_Is_Read_Or_Has_A_Default(string? value, string expected) =>
		Assert.Equal(expected, Config.ReadSettings(With(value)).HomeServer.ToString());

	[Theory]
	[InlineData("")]
	[InlineData("bind:53")]
	[InlineData("10.18.7.2")] // no port
	public void A_Home_Server_That_Can_Not_Be_Read_Stops_The_App(string value) =>
		Assert.Throws<InvalidOperationException>(() => Config.ReadSettings(With(value)));

	private static IConfigurationRoot With(string? homeServer) =>
		new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?> { ["Rivendell:HomeServer"] = homeServer })
			.Build();
}

// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Microsoft.Extensions.Configuration;
using Wrap.Extensions;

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

	[Theory]
	[InlineData(null, "http://10.18.7.1:8080/")]
	[InlineData("http://192.0.2.1:81", "http://192.0.2.1:81/")]
	public void The_Relay_Is_Read_Or_Has_A_Default(string? value, string expected) =>
		Assert.Equal(expected, Config.ReadSettings(With(value, "Relay")).Relay.ToString());

	[Theory]
	[InlineData("")]
	[InlineData("10.18.7.1:8080")]
	[InlineData("file:///etc/passwd")]
	public void A_Relay_That_Can_Not_Be_Read_Stops_The_App(string value) =>
		Assert.Throws<InvalidOperationException>(() => Config.ReadSettings(With(value, "Relay")));

	[Theory]
	[InlineData(null, "")]
	[InlineData("", "")]
	[InlineData("192.0.2.1", "192.0.2.1")]
	public void The_Primary_Address_Is_Read_If_There_Is_One(string? value, string expected) =>
		Assert.Equal(
			expected,
			Config.ReadSettings(With(value, "PrimaryAddress")).PrimaryAddress.Match(
				fNone: () => "", fSome: x => x.ToString()));

	[Theory]
	[InlineData("<remote-ipv4>")] // not filled in
	[InlineData("2001:db8::1")]
	[InlineData("192.0.2")]
	public void A_Primary_Address_That_Can_Not_Be_Read_Stops_The_App(string value) =>
		Assert.Throws<InvalidOperationException>(() => Config.ReadSettings(With(value, "PrimaryAddress")));

	private static IConfigurationRoot With(string? value, string key = "HomeServer") =>
		new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?> { [$"Rivendell:{key}"] = value })
			.Build();
}

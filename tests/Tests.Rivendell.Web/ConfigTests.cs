// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Microsoft.Extensions.Configuration;
using Rivendell.Bind;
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

	[Fact]
	public void Alerts_Need_Both_An_Address_And_A_Token()
	{
		// Act
		var none = Ntfy(null, null);
		var empty = Ntfy("", ""); // what Docker Compose gives for a setting that isn't in .env
		var both = Ntfy("https://ntfy.example.com/topic", "secret");

		// Assert
		none.AssertNone();
		empty.AssertNone();
		Assert.Equal(new(new("https://ntfy.example.com/topic"), "secret"), both.AssertSome());
	}

	[Theory]
	[InlineData("https://ntfy.example.com/topic", "")]
	[InlineData("", "secret")]
	[InlineData("ntfy.example.com/topic", "secret")]
	[InlineData("file:///topic", "secret")]
	public void Settings_For_Alerts_That_Are_Not_Right_Stop_The_App_And_Do_Not_Show_The_Token(string url, string token)
	{
		// Act
		var thrown = Assert.Throws<InvalidOperationException>(() => Ntfy(url, token));

		// Assert
		Assert.DoesNotContain("secret", thrown.Message);
	}

	[Theory]
	[InlineData(null, 600)]
	[InlineData("00:00:01", 1)]
	public void The_Time_Before_An_Alert_About_Bind_Is_Read_Or_Has_A_Default(string? value, int seconds) =>
		Assert.Equal(
			TimeSpan.FromSeconds(seconds), Config.ReadSettings(With(value, "BindAlertAfter")).BindAlertAfter);

	[Theory]
	[InlineData("soon")]
	[InlineData("-00:00:01")]
	public void A_Time_That_Can_Not_Be_Read_Stops_The_App(string value) =>
		Assert.Throws<InvalidOperationException>(() => Config.ReadSettings(With(value, "BindAlertAfter")));

	private static Maybe<NtfyTopic> Ntfy(string? url, string? token) =>
		Config.ReadSettings(new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?>
			{
				["Rivendell:NtfyUrl"] = url,
				["Rivendell:NtfyToken"] = token,
			})
			.Build()).Ntfy;

	private static IConfigurationRoot With(string? value, string key = "HomeServer") =>
		new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?> { [$"Rivendell:{key}"] = value })
			.Build();
}

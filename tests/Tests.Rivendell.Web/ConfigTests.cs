// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting.Internal;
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
	[InlineData("/topic", "secret")] // a file's address on Linux
	[InlineData("https://", "secret")]
	public void Settings_For_Alerts_That_Are_Not_Right_Stop_The_App_And_Do_Not_Show_The_Token(string url, string token)
	{
		// Act
		var thrown = Assert.Throws<InvalidOperationException>(() => Ntfy(url, token));
		var allowed = Assert.Throws<InvalidOperationException>(() => Ntfy(url, token, "true"));

		// Assert
		Assert.DoesNotContain("secret", thrown.Message);
		Assert.DoesNotContain("secret", allowed.Message);
	}

	// the token would go unencrypted with every alert (#153)
	[Theory]
	[InlineData("http://ntfy.example.com/topic", null)]
	[InlineData("HTTP://ntfy.example.com/topic", null)]
	[InlineData("http://ntfy.example.com/topic", "")] // what Docker Compose gives for a setting that isn't in .env
	[InlineData("http://ntfy.example.com/topic", "false")]
	[InlineData("http://ntfy.example.com/topic", "0")]
	[InlineData("http://ntfy.example.com/topic", "1")]
	[InlineData("http://ntfy.example.com/topic", "yes")]
	[InlineData("http://ntfy.example.com/topic", "True")]
	[InlineData("http://ntfy.example.com/topic", " true")]
	public void A_Topic_Over_Plain_Http_Stops_The_App_Unless_It_Is_Allowed(string url, string? allowHttp)
	{
		// Act
		var thrown = Assert.Throws<InvalidOperationException>(() => Ntfy(url, "secret", allowHttp));

		// Assert
		Assert.Contains("Rivendell__NtfyAllowHttp=true", thrown.Message);
		Assert.DoesNotContain("secret", thrown.Message);
		Assert.DoesNotContain("ntfy.example.com", thrown.Message);
	}

	[Theory]
	[InlineData("http://ntfy.example.com/topic", "true", "http://ntfy.example.com/topic")]
	[InlineData("HTTP://ntfy.example.com/topic", "true", "http://ntfy.example.com/topic")]
	[InlineData("https://ntfy.example.com/topic", "true", "https://ntfy.example.com/topic")]
	[InlineData("Https://ntfy.example.com/topic", null, "https://ntfy.example.com/topic")]
	[InlineData("HTTPS://ntfy.example.com/topic", "rubbish", "https://ntfy.example.com/topic")]
	public void A_Topic_Is_Read_Over_Https_Or_Over_Plain_Http_If_That_Is_Allowed(
		string url, string? allowHttp, string expected) =>
		Assert.Equal(expected, Ntfy(url, "secret", allowHttp).AssertSome().Address.ToString());

	[Theory]
	[InlineData("true")]
	[InlineData("false")]
	[InlineData("rubbish")]
	public void Allowing_Plain_Http_Does_Not_Turn_Alerts_On(string allowHttp)
	{
		// Act
		var result = Ntfy("", "", allowHttp);

		// Assert
		result.AssertNone();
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

	[Theory]
	[InlineData(null, 28)]
	[InlineData("", 28)]
	[InlineData("1209600", 14)]
	public void How_Long_Backups_Are_Kept_Is_Read_Or_Has_A_Default(string? value, int days) =>
		Assert.Equal(TimeSpan.FromDays(days), Config.ReadSettings(With(value, "BackupKeepSeconds")).BackupKeepFor);

	// 'docker exec' runs the app for a test alert without the start script, so it sees what .env has (#287)
	[Fact]
	public void The_Time_To_Keep_Backups_That_The_Start_Script_Reads_Is_Not_Read_By_The_App() =>
		Assert.Equal(TimeSpan.FromDays(28), Config.ReadSettings(With("2wk", "BackupKeepFor")).BackupKeepFor);

	[Theory]
	[InlineData("14day")]
	[InlineData("-1")]
	public void A_Time_To_Keep_Backups_That_Can_Not_Be_Read_Stops_The_App(string value) =>
		Assert.Throws<InvalidOperationException>(() => Config.ReadSettings(With(value, "BackupKeepSeconds")));

	// without it, anything that can reach the app could send a user name (#150)
	[Theory]
	[InlineData("Production", null)]
	[InlineData("Production", "")]
	[InlineData("Production", "0123456789abcdef0123456789abcde")] // too short to be hard to guess
	[InlineData("Development", "short")]
	public void A_Proxy_Secret_That_Is_Missing_Or_Short_Stops_The_App_And_Is_Not_Shown(string environment, string? value)
	{
		// Act
		var thrown = Assert.Throws<InvalidOperationException>(() => Access(environment, value));

		// Assert
		Assert.Contains("Rivendell__ProxySecret", thrown.Message);
		Assert.DoesNotContain("short", thrown.Message);
	}

	[Theory]
	[InlineData("Production", "0123456789abcdef0123456789abcdef")]
	[InlineData("Development", "0123456789abcdef0123456789abcdef")]
	[InlineData("Development", null)] // the stand-in user needs no proxy
	[InlineData("Development", "")]
	public void The_Proxy_Secret_Is_Read_And_Only_Development_Can_Do_Without(string environment, string? value) =>
		Assert.Equal(value ?? "", Access(environment, value).Secret);

	private static Access Access(string environment, string? secret) =>
		Config.ReadAccess(
			With(secret, "ProxySecret"),
			new HostingEnvironment { EnvironmentName = environment });

	private static Maybe<NtfyTopic> Ntfy(string? url, string? token, string? allowHttp = null) =>
		Config.ReadSettings(new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?>
			{
				["Rivendell:NtfyUrl"] = url,
				["Rivendell:NtfyToken"] = token,
				["Rivendell:NtfyAllowHttp"] = allowHttp,
			})
			.Build()).Ntfy;

	private static IConfigurationRoot With(string? value, string key = "HomeServer") =>
		new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?> { [$"Rivendell:{key}"] = value })
			.Build();
}

// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using Rivendell.Domain;
using static Rivendell.App.Tests.PublishFixture;

namespace Rivendell.App.Tests;

/// <summary>
/// Setting a zone up at a provider with nothing but the web interface (#69).
/// </summary>
public class ProviderSetupTests
{
	[Fact]
	public async Task A_Known_Provider_Needs_Nothing_Filled_In_And_Its_Zone_Says_What_To_Paste()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();

		// Act
		var added = await ProviderPages.AddAsync(Values(("kind", "Hetzner")), fixture.Editor);
		var again = await ProviderPages.AddAsync(Values(("kind", "Hetzner")), fixture.Editor);
		var zone = await AddZoneAsync(fixture);

		// Assert
		Assert.IsType<Done<FormModel>>(added.AssertOk());
		Assert.Single(Assert.IsType<Again<FormModel>>(again.AssertOk()).Page.Problems);
		var setup = Assert.Single(zone.Setups);
		var secret = Pasted(setup)["TSIG secret"];
		Assert.Equal(
			[
				("Command", "./rv check example.com"), ("Zone", "example.com"), ("Primary (master)", "198.51.100.1"),
				("Port", "53"), ("TSIG key name", "example.com.198.51.100.1"), ("TSIG algorithm", "hmac-sha256"),
				("TSIG secret", secret), ("Command", "./rv check"),
			],
			setup.Steps.SelectMany(x => x.Values).Select(x => (x.Label, x.Value)));
		Assert.Contains($"key \"example.com.198.51.100.1\" {{ algorithm hmac-sha256; secret \"{secret}\"; }};", fixture.ConfText());
	}

	[Theory]
	[InlineData("HurricaneElectric", "./rv provider hurricane")]
	[InlineData("Other", "./rv provider 192.0.2.53,192.0.2.54")]
	public async Task A_Provider_That_The_Remote_Must_Let_In_Comes_With_The_Command_For_It(string kind, string command)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		await ProviderPages.AddAsync(
			Values(
				("kind", kind), ("name", "Mine"), ("nameservers", "ns.example.net"),
				("transfer-ips", "192.0.2.53 2001:db8::1"), ("notify-ips", "192.0.2.53 192.0.2.54")),
			fixture.Editor);

		// Act
		var setup = Assert.Single((await AddZoneAsync(fixture)).Setups);

		// Assert: first, because a provider may try to copy the zone as soon as it is added there
		Assert.Equal(command, setup.Steps[0].Values[0].Value);
	}

	[Theory]
	[InlineData("serves", false)]
	[InlineData("out of date", false)] // it has been set up
	[InlineData("not served", true)]
	[InlineData("no answer", true)]
	[InlineData("not checked", true)]
	public async Task The_Steps_Are_Open_Until_The_Provider_Serves_The_Zone(string found, bool open)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		await ProviderPages.AddAsync(Values(("kind", "Hetzner")), fixture.Editor);
		await AddZoneAsync(fixture);
		var zone = (await fixture.Editor.Zones(Ct)).AssertOk().Single();
		Result<Maybe<uint>> serial = found switch
		{
			"serves" => M.Wrap(zone.Serial),
			"out of date" => M.Wrap(1u),
			"not served" => (Maybe<uint>)M.None,
			_ => R.Fail("It did not answer"),
		};
		fixture.Seen = found == "not checked"
			? M.None
			: new Observation(
				zone.Serial,
				M.Wrap(zone.Serial),
				ImmutableDictionary<IPAddress, Result<Maybe<uint>>>.Empty
					.Add(zone.Providers[0].Provider.NsAddresses[0], serial),
				ImmutableArray<DomainName>.Empty,
				Now);

		// Act
		var page = (await ZonePages.ViewAsync(zone.Id, fixture.Editor, Ct)).AssertOk();

		// Assert
		Assert.Equal(open, page.Setups[0].Open);
	}

	[Fact]
	public async Task A_Key_Can_Be_Changed_Or_Its_Secret_Made_Again()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var (provider, key) = zone.Providers[0];

		// Act
		var form = (await ProviderSetups.KeyAsync(zone.Id, provider.Id, fixture.Editor, Ct)).AssertOk();
		var saved = await SaveAsync("their-key", " b2xk ");
		var after = await LoadKeyAsync();
		var conf = fixture.ConfText();
		var empty = await SaveAsync(" ", "b2xk");
		var unsafeName = await SaveAsync("a\"b", "b2xk");
		var unsafeSecret = await SaveAsync("their-key", "b2xk\"; };");
		// a zone with one provider can't untick it, so this is the only way to a new key
		var renewed = await SaveAsync("their-key", "");
		var made = await LoadKeyAsync();
		var missing = await ProviderSetups.KeyAsync(zone.Id, provider.Id + 1, fixture.Editor, Ct);

		// Assert
		Assert.Equal([key.Name, key.Secret.AssertSome()], form.Fields.Select(x => x.Value));
		Assert.IsType<Done<FormModel>>(saved.AssertOk());
		Assert.Equal(new("their-key", "b2xk"), after);
		Assert.Contains("allow-transfer { key \"their-key\"; };", conf);
		Assert.NotEmpty(Assert.IsType<Again<FormModel>>(empty.AssertOk()).Page.Fields[0].Problems);
		Assert.NotEmpty(Assert.IsType<Again<FormModel>>(unsafeName.AssertOk()).Page.Problems);
		Assert.NotEmpty(Assert.IsType<Again<FormModel>>(unsafeSecret.AssertOk()).Page.Problems);
		Assert.IsType<Done<FormModel>>(renewed.AssertOk());
		Assert.Equal("their-key", made.Name);
		Assert.Equal(32, Convert.FromBase64String(made.Secret.AssertSome()).Length);
		missing.AssertFailure().AssertKind(FailureKind.NotFound);

		Task<Result<Submitted<FormModel>>> SaveAsync(string name, string secret) =>
			ProviderSetups.SaveKeyAsync(zone.Id, provider.Id, Values(("tsig-key", name), ("tsig-secret", secret)), fixture.Editor, Ct);

		async Task<TsigKey> LoadKeyAsync() =>
			(await fixture.LoadAsync(zone.Id)).Providers[0].Key;
	}

	// some providers have one key for each account, and not for each zone
	[Fact]
	public async Task Two_Zones_Can_Use_One_Key()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var provider = (await fixture.AddAsync()).Providers[0].Provider;
		var other = await fixture.AddAsync("example.org");

		// Act
		var saved = await ProviderSetups.SaveKeyAsync(
			other.Id, provider.Id, Values(("tsig-key", "account"), ("tsig-secret", "b2xk")), fixture.Editor, Ct);
		var first = (await fixture.Editor.Zones(Ct)).AssertOk().First(x => x.Id != other.Id);
		var both = await ProviderSetups.SaveKeyAsync(
			first.Id, provider.Id, Values(("tsig-key", "account"), ("tsig-secret", "b2xk")), fixture.Editor, Ct);

		// Assert
		Assert.IsType<Done<FormModel>>(saved.AssertOk());
		Assert.IsType<Done<FormModel>>(both.AssertOk());
		Assert.Single(fixture.ConfText().Split('\n'), x => x.StartsWith("key ", StringComparison.Ordinal));
	}

	[Fact]
	public async Task A_Key_From_Before_Is_Read_From_Its_File_And_Shown_As_Lost_Until_Then()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		await ProviderPages.AddAsync(Values(("kind", "Hetzner")), fixture.Editor); // it has nameserver addresses
		var zone = await fixture.AddAsync();
		var lost = zone.Providers[0] with { Key = new("old-key", M.None) };
		(await fixture.PublishAsync(new EditZone(zone.Id, x => x with { Providers = [lost] }, PublishReason.Edit)))
			.AssertOk();
		fixture.Seen = new Observation(
			1, M.Wrap(1u), ImmutableDictionary<IPAddress, Result<Maybe<uint>>>.Empty
				.Add(lost.Provider.NsAddresses[0], M.Wrap(1u)), ImmutableArray<DomainName>.Empty, Now); // it still answers

		// Act
		var noFolder = await KeyImport.RunAsync(fixture.Settings, Ct);
		var before = (await ZonePages.ViewAsync(zone.Id, fixture.Editor, Ct)).AssertOk();
		Directory.CreateDirectory(fixture.Keys);
		await File.WriteAllTextAsync(
			Path.Combine(fixture.Keys, "old-key.key"),
			"key \"old-key\" {\n\talgorithm hmac-sha256;\n\tsecret \"b2xk+/==\";\n};\n",
			Ct);
		var added = await KeyImport.RunAsync(fixture.Settings, Ct);
		var log = await fixture.SyncAsync();

		// Assert
		Assert.Equal((0, 1), (noFolder.AssertOk(), added.AssertOk()));
		Assert.Contains("old-key", Assert.Single(before.Setups[0].Steps).Text);
		Assert.True(before.Setups[0].Open);
		Assert.Empty(log);
		Assert.Contains("key \"old-key\" { algorithm hmac-sha256; secret \"b2xk+/==\"; };", fixture.ConfText());
	}

	private static async Task<ZonePage> AddZoneAsync(PublishFixture fixture)
	{
		var provider = Assert.Single((await fixture.Editor.Providers(Ct)).AssertOk());
		var added = await ZoneForms.AddAsync(
			Values(("name", "example.com"), ("providers", $"{provider.Id}")), fixture.Editor, Ct);
		Assert.IsType<Done<FormModel>>(added.AssertOk());
		var zone = Assert.Single((await fixture.Editor.Zones(Ct)).AssertOk());
		return (await ZonePages.ViewAsync(zone.Id, fixture.Editor, Ct)).AssertOk();
	}

	private static Dictionary<string, string> Pasted(ProviderSetup setup) =>
		setup.Steps.SelectMany(x => x.Values).Where(x => x.Label != "Command").ToDictionary(x => x.Label, x => x.Value);

	private static FormValues Values(params (string Key, string Value)[] fields) =>
		new(fields.ToImmutableDictionary(x => x.Key, x => x.Value));
}

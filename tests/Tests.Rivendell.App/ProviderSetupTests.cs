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
	public async Task A_Known_Provider_Needs_Nothing_Filled_In_And_The_Settings_Say_What_To_Paste()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();

		// Act
		var added = await ProviderPages.AddAsync(Values(("kind", "Hetzner")), fixture.Editor);
		var again = await ProviderPages.AddAsync(Values(("kind", "Hetzner")), fixture.Editor);
		var settings = await AddZoneAsync(fixture);

		// Assert
		Assert.IsType<Done<FormModel>>(added.AssertOk());
		Assert.Single(Assert.IsType<Again<FormModel>>(again.AssertOk()).Page.Problems);
		var setup = Assert.Single(settings.Setups);
		var secret = setup.Steps.SelectMany(x => x.Values).Single(x => x.Label == "TSIG key").Value;
		Assert.Equal(
			[
				("Command", "./rv provider hetzner"), ("Command", "./rv check example.com"), ("Zone", "example.com"), ("Primary", "198.51.100.1"),
				("Port", "53"), ("TSIG key", secret), ("TSIG algorithm", "hmac-sha256"),
				("TSIG key name", "example.com.198.51.100.1"), ("Command", "./rv check"),
				("Nameserver", "ns1.first-ns.de"), ("Nameserver", "robotns2.second-ns.de"),
				("Nameserver", "robotns3.second-ns.com"),
			],
			setup.Steps.SelectMany(x => x.Values).Select(x => (x.Label, x.Value)));
		// the status page may have said to take its addresses out of SECONDARIES before a zone used it (#254)
		Assert.Contains("\"Providers let in\" on the status page is green, skip it", setup.Steps[0].Text);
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

	// so that they can be pasted from top to bottom (#191)
	[Theory]
	[InlineData("Hetzner", "Zone", "Primary", "Port", "TSIG key", "TSIG algorithm", "TSIG key name")]
	[InlineData(
		"HurricaneElectric", "Zone", "Primary (master)", "Port", "TSIG algorithm", "TSIG key name", "TSIG secret")]
	[InlineData("Other", "Zone", "Primary (master)", "Port", "TSIG key name", "TSIG algorithm", "TSIG secret")]
	public async Task What_To_Paste_Is_In_The_Order_Of_The_Providers_Form(string kind, params string[] labels)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (zone, _) = await AddWithAsync(fixture, kind);

		// Act
		var steps = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Setups[0].Steps;

		// Assert
		var add = Assert.Single(steps, x => x.Values.Any(v => v.Label == "Zone"));
		Assert.Equal(labels, add.Values.Select(x => x.Label));
	}

	// Hurricane Electric refuses a zone until its nameservers are listed at the registrar. Any other provider must copy
	// the zone before it is listed, or it would be asked for a zone that it doesn't have (#112)
	[Theory]
	[InlineData("HurricaneElectric", true, "ns1.he.net", "ns2.he.net", "ns3.he.net", "ns4.he.net", "ns5.he.net")]
	[InlineData("Hetzner", false, "ns1.first-ns.de", "robotns2.second-ns.de", "robotns3.second-ns.com")]
	[InlineData("Other", false, "ns.example.net")]
	public async Task Nameservers_Go_In_At_The_Registrar_Before_The_Zone_Is_Added_Only_At_Hurricane_Electric(
		string kind,
		bool before,
		params string[] nameservers)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (zone, _) = await AddWithAsync(fixture, kind);

		// Act
		var steps = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Setups[0].Steps;

		// Assert
		var registrar = Assert.Single(steps, x => x.Values.Any(v => v.Label == "Nameserver"));
		var add = Assert.Single(steps, x => x.Values.Any(v => v.Label == "Zone"));
		Assert.Equal(nameservers, registrar.Values.Select(x => x.Value));
		Assert.Equal(before ? steps.IndexOf(add) - 1 : steps.Length - 1, steps.IndexOf(registrar));

		// what would break the domain comes before the change. Even a spare one can have a DS record
		Assert.StartsWith("If the domain has a DS record", registrar.Text);
		Assert.InRange(
			registrar.Text.IndexOf("If it is in use, ", StringComparison.Ordinal),
			0,
			registrar.Text.IndexOf("add these", StringComparison.Ordinal));

		// why to hurry, and what the refusal looks like when nothing is wrong (#127)
		Assert.Equal(before, registrar.Text.Contains(
			"anyone with an account at Hurricane Electric could add it", StringComparison.Ordinal));
		Assert.Equal(before, registrar.Text.Contains(
			"\"You must delegate to one or more of the slave nameservers\"", StringComparison.Ordinal));
		Assert.Equal(before, registrar.Text.Contains("take a day or so", StringComparison.Ordinal));
	}

	// the relay would drop what it sends from an address that isn't let in (#67)
	[Fact]
	public async Task The_Remote_Lets_In_The_Nameservers_If_No_Other_Addresses_Are_Given()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		await ProviderPages.AddAsync(
			Values(
				("kind", "Other"), ("name", "Mine"), ("nameservers", "ns.example.net"),
				("ns-addresses", "192.0.2.53 2001:db8::1")),
			fixture.Editor);

		// Act
		var setup = Assert.Single((await AddZoneAsync(fixture)).Setups);

		// Assert
		Assert.Equal("./rv provider 192.0.2.53", setup.Steps[0].Values[0].Value);
	}

	[Theory]
	[InlineData("serves", "", true)]
	[InlineData("one is behind", "", false)] // the same as its mark under Status
	[InlineData("out of date", "", false)] // it has been set up
	[InlineData("not served", "Hetzner needs setting up:", false)]
	[InlineData("no answer", "If Hetzner isn't set up yet,", false)] // it may have been, long ago
	[InlineData("not checked", "If Hetzner isn't set up yet,", false)]
	[InlineData("not listed", "The registrar doesn't list all of Hetzner's nameservers yet:", false)] // the last step
	[InlineData("partly listed", "The registrar doesn't list all of Hetzner's nameservers yet:", false)]
	[InlineData("registrar not known", "", true)]
	public async Task The_Steps_Are_Open_Until_The_Provider_Serves_The_Zone_And_Is_Listed_And_Then_Ticked(
		string found,
		string notice,
		bool ticked)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		await ProviderPages.AddAsync(Values(("kind", "Hetzner")), fixture.Editor);
		await AddZoneAsync(fixture);
		var zone = (await fixture.Editor.Zones(Ct)).AssertOk().Single();
		Result<Maybe<uint>> serial = found switch
		{
			"serves" or "one is behind" or "not listed" or "partly listed" or "registrar not known" =>
				M.Wrap(zone.Serial),
			"out of date" => M.Wrap(1u),
			"not served" => (Maybe<uint>)M.None,
			_ => R.Fail("It did not answer"),
		};
		var names = zone.Providers[0].Provider.NsNames;
		Result<ImmutableArray<DomainName>> registrar = found switch
		{
			"not listed" => ImmutableArray<DomainName>.Empty,
			"partly listed" => names[..1],
			"registrar not known" => R.Fail("It did not answer"),
			_ => names,
		};
		var addresses = zone.Providers[0].Provider.NsAddresses;
		var others = found == "one is behind" ? M.Wrap(1u) : serial;
		fixture.Seen = found == "not checked"
			? M.None
			: new Observation(
				zone.Serial,
				M.Wrap(zone.Serial),
				addresses.ToImmutableDictionary(x => x, x => x.Equals(addresses[0]) ? serial : others),
				registrar,
				Now);

		// Act
		var setup = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Setups[0];
		var page = (await ZonePages.ViewAsync(zone.Id, fixture.Editor, Ct)).AssertOk();

		// Assert: the steps are on another page, so the zone's own says when they are needed (#94)
		Assert.Equal((notice.Length > 0, ticked), (setup.Open, setup.UpToDate));
		Assert.Equal(notice.Length > 0 ? [notice] : [], page.Notices.Select(x => x.Label));
		Assert.All(page.Notices, x => Assert.Equal($"/zones/{zone.Id}/settings#{setup.Id}", x.Url));
	}

	// the likeliest mistakes when setting a provider up, which only BIND's log explains (#76)
	[Theory]
	[InlineData("Hetzner", TransferOutcome.Denied, "", "without a key")]
	[InlineData("Hetzner", TransferOutcome.Denied, "other-key", "with the key other-key")]
	[InlineData("Hetzner", TransferOutcome.UnknownKey, "other-key", "Hetzner makes the name from")]
	[InlineData("HurricaneElectric", TransferOutcome.UnknownKey, "other-key", "Use the name below there. If you")]
	[InlineData("Other", TransferOutcome.UnknownKey, "other-key", "make a new key with that name")]
	[InlineData("Other", TransferOutcome.WrongSecret, "", "the wrong secret for the key")]
	[InlineData("Other", TransferOutcome.WrongClock, "", "too far apart")]
	public async Task The_Page_Says_Why_The_Provider_Was_Refused(
		string kind,
		TransferOutcome outcome,
		string key,
		string expected)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (zone, chosen) = await AddWithAsync(fixture, kind);
		var ours = outcome is TransferOutcome.WrongSecret or TransferOutcome.WrongClock;
		var editor = WithLog(
			fixture,
			new TransferEntry(
				Now,
				chosen.Provider.TransfersFrom.FirstOrDefault(IPAddress.Loopback),
				ours ? chosen.Key.Name : key,
				outcome == TransferOutcome.Denied ? zone.Name : M.None,
				outcome));

		// Act
		var page = (await ZoneForms.SettingsAsync(zone.Id, editor, Ct)).AssertOk();
		var editing = (await RecordForm.ViewAsync(zone.Id, RecordForm.NewId, Values(), editor, Ct)).AssertOk();

		// Assert
		var refusal = page.Setups[0].Refusal.AssertSome();
		Assert.Contains(expected, refusal);
		Assert.Contains("2026-12-19 12:00:00Z", refusal);
		Assert.Equal([$"Home refused {chosen.Provider.Name}:"], editing.Notices.Select(x => x.Label));
	}

	// after a new key is made, the provider goes on serving its old copy until that expires, but can't get a new one
	[Theory]
	[InlineData(TransferOutcome.UnknownKey, 0, 0, false)]
	[InlineData(TransferOutcome.UnknownKey, 1, 0, true)] // it has an old copy
	[InlineData(TransferOutcome.UnknownKey, 0, 1, true)] // the last check was before the last change
	[InlineData(TransferOutcome.WrongSecret, 0, 0, false)]
	[InlineData(TransferOutcome.WrongSecret, 1, 0, true)]
	public async Task A_Refusal_Is_Shown_Unless_The_Provider_Is_Up_To_Date(
		TransferOutcome outcome,
		uint providerBehind,
		uint checkBehind,
		bool shown)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (zone, chosen) = await AddWithAsync(fixture, "Hetzner");
		var home = zone.Serial - checkBehind;
		fixture.Seen = new Observation(
			home, M.Wrap(home), ImmutableDictionary<IPAddress, Result<Maybe<uint>>>.Empty
				.Add(chosen.Provider.NsAddresses[0], M.Wrap(home - providerBehind)), chosen.Provider.NsNames, Now);
		var refused = new TransferEntry(
			Now,
			chosen.Provider.TransfersFrom[0],
			outcome == TransferOutcome.UnknownKey ? "old-key" : chosen.Key.Name,
			M.None,
			outcome);

		// Act
		var setup = (await ZoneForms.SettingsAsync(zone.Id, WithLog(fixture, refused), Ct)).AssertOk().Setups[0];

		// Assert
		Assert.Equal((shown, shown), (setup.Refusal is Some<string>, setup.Open));
	}

	// 1984's form has nothing but the zone and the primary (#215)
	[Theory]
	[InlineData(
		"NineteenEightyFour",
		"./rv provider 93.95.224.6", // not its nameservers, which don't ask for the zone (#253)
		"allow-transfer { 93.95.224.6; };",
		"also-notify { 93.95.224.6; };",
		"Zone", "Primary (master)")]
	[InlineData(
		"Afraid", "./rv provider 69.65.50.192,69.65.50.223", "allow-transfer { 69.65.50.192; };",
		"also-notify { 69.65.50.223; };",
		"Zone", "Primary (master)", "Port")]
	public async Task A_Known_Provider_Without_TSIG_Has_A_Warning_Only_When_It_Is_Added_And_No_Key(
		string kind,
		string command,
		string letIn,
		string notified,
		params string[] labels)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var form = ProviderPages.New(Values(("kind", kind)));
		var (zone, chosen) = await AddWithAsync(fixture, kind);

		// Act
		var setup = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Setups[0];
		var edit = (await ProviderPages.EditAsync(chosen.Provider.Id, FormValues.Empty, fixture.Editor, Ct)).AssertOk();
		var key = await ProviderSetups.KeyAsync(zone.Id, chosen.Provider.Id, fixture.Editor, Ct);
		var newKey = await NewKeyAsync(fixture, zone, "a-key");

		// Assert
		Assert.Single(form.Fields); // nothing to fill in
		Assert.Contains("doesn't support TSIG", Assert.Single(form.Warnings));
		Assert.DoesNotContain("doesn't support TSIG", Assert.Single(edit.Warnings)); // it was chosen long ago (#225)
		Assert.DoesNotContain(edit.Fields, x => x.Key == "supports-tsig"); // it is known not to
		setup.KeyUrl.AssertNone();
		Assert.Equal(command, setup.Steps[0].Values[0].Value);
		Assert.Equal(
			labels, Assert.Single(setup.Steps, x => x.Values.Any(v => v.Label == "Zone")).Values.Select(x => x.Label));
		Assert.Contains(letIn, fixture.ConfText());
		Assert.Contains(notified, fixture.ConfText());
		Assert.DoesNotContain("key \"", fixture.ConfText());
		key.AssertFailure().AssertKind(FailureKind.NotFound);
		newKey.AssertFailure().AssertKind(FailureKind.NotFound);
	}

	[Fact]
	public async Task Another_Provider_Needs_A_Key_Unless_The_Box_Is_Unticked()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (zone, chosen) = await AddWithAsync(fixture, "Other");
		var id = chosen.Provider.Id;
		(string, string)[] details =
			[("name", "Mine"), ("nameservers", "ns.example.net"), ("transfer-ips", "192.0.2.53")];

		// Act
		var form = ProviderPages.New(Values(("kind", "Other")));
		var unticked = Values([.. details, ("tsig-asked", "yes")]);
		var choosing = (await ProviderPages.EditAsync(id, unticked, fixture.Editor, Ct)).AssertOk();
		await ProviderPages.SaveAsync(id, unticked, fixture.Editor, Ct);
		var edit = (await ProviderPages.EditAsync(id, FormValues.Empty, fixture.Editor, Ct)).AssertOk();

		// Assert
		Assert.True(form.Fields.Single(x => x.Key == "supports-tsig").Choices[0].Selected);
		Assert.Empty(form.Warnings);
		Assert.Equal(2, choosing.Warnings.Length); // apart, because they are about different things (#225)
		Assert.Contains("doesn't support TSIG", choosing.Warnings[1]);
		Assert.Single(edit.Warnings);
		Assert.False(edit.Fields.Single(x => x.Key == "supports-tsig").Choices[0].Selected);
		Assert.Contains("allow-transfer { 192.0.2.53; };", fixture.ConfText());
	}

	// nothing else could ever let it in, and the relay and home have only IPv4. A known one can lose its addresses too
	[Theory]
	[InlineData("Other", "", "", "ns-addresses")]
	[InlineData("Other", "2001:db8::1", "", "ns-addresses")]
	[InlineData("Other", "192.0.2.53", "", "")]
	[InlineData("Other", "", "192.0.2.53", "")]
	[InlineData("Other", "192.0.2.53", "2001:db8::1", "transfer-ips")] // the nameservers' are not used then
	[InlineData("NineteenEightyFour", "", "", "ns-addresses")]
	public async Task A_Provider_Without_TSIG_Must_Have_An_IPv4_Address(
		string kind,
		string nameserver,
		string transfer,
		string wrong)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		await ProviderPages.AddAsync(
			Values(("kind", kind), ("name", "Mine"), ("nameservers", "ns.example.net")), fixture.Editor);
		var provider = Assert.Single((await fixture.Editor.Providers(Ct)).AssertOk());
		var values = Values(
			("tsig-asked", "yes"), ("name", "Mine"), ("nameservers", "ns.example.net"), ("ns-addresses", nameserver),
			("transfer-ips", transfer));

		// Act
		var result = (await ProviderPages.SaveAsync(provider.Id, values, fixture.Editor, Ct)).AssertOk();

		// Assert
		var problems = result is Again<FormModel>(var form) ? form.Fields.Where(x => !x.Problems.IsEmpty) : [];
		Assert.Equal(wrong.Length > 0 ? [wrong] : [], problems.Select(x => x.Key));
	}

	// a key is more to set up, so it is worth knowing before one is chosen
	[Fact]
	public async Task Each_List_Of_Providers_Says_Which_Need_A_Key()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		await ProviderPages.AddAsync(Values(("kind", "Hetzner")), fixture.Editor);
		await ProviderPages.AddAsync(Values(("kind", "NineteenEightyFour")), fixture.Editor);

		// Act
		var form = (await ZoneForms.NewAsync(fixture.Editor, Ct)).AssertOk();
		var list = (await ProviderPages.ViewAsync(fixture.Editor, Ct)).AssertOk();

		// Assert
		string[] expected = ["1984", "Hetzner (TSIG)"];
		Assert.Equal(expected, form.Fields.Single(x => x.Key == "providers").Choices.Select(x => x.Label));
		Assert.Equal(expected, list.Providers.Select(x => x.Name));
	}

	[Theory]
	[InlineData(TransferOutcome.UnknownKey, "192.0.2.53", "old-key", "Remove the key there")]
	[InlineData(TransferOutcome.Denied, "192.0.2.54", "", "from 192.0.2.54, which isn't one of its transfer addresses")]
	public async Task The_Page_Says_Why_A_Provider_Without_TSIG_Was_Refused(
		TransferOutcome outcome,
		string from,
		string key,
		string expected)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		await ProviderPages.AddAsync(
			Values(
				("kind", "Other"), ("name", "Mine"), ("nameservers", "ns.example.net"), ("tsig-asked", "yes"),
				("transfer-ips", "192.0.2.53"), ("notify-ips", "192.0.2.54")),
			fixture.Editor);
		await AddZoneAsync(fixture);
		var zone = Assert.Single((await fixture.Editor.Zones(Ct)).AssertOk());
		var editor = WithLog(
			fixture,
			new(Now, IPAddress.Parse(from), key, outcome == TransferOutcome.Denied ? zone.Name : M.None, outcome));

		// Act
		var setup = (await ZoneForms.SettingsAsync(zone.Id, editor, Ct)).AssertOk().Setups[0];

		// Assert
		Assert.Contains(expected, setup.Refusal.AssertSome());
	}

	// both zones have the key that the provider had before #69
	[Fact]
	public async Task A_Wrong_Secret_For_A_Shared_Key_May_Be_About_Another_Zone()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (zone, chosen) = await AddWithAsync(fixture, "Other");
		var refused = new TransferEntry(
			Now, IPAddress.Loopback, chosen.Key.Name, M.None, TransferOutcome.WrongSecret);
		var alone = WithLog(fixture, refused);
		var other = zone with { Id = zone.Id + 1 };
		var sharing = alone with { Zones = _ => R.Wrap<ImmutableArray<Zone>>([zone, other]).AsTask() };

		// Act
		var own = (await ZoneForms.SettingsAsync(zone.Id, alone, Ct)).AssertOk().Setups[0].Refusal.AssertSome();
		var either = (await ZoneForms.SettingsAsync(zone.Id, sharing, Ct)).AssertOk().Setups[0].Refusal.AssertSome();

		// Assert
		Assert.DoesNotContain("Other zones use that key", own);
		Assert.Contains("Other zones use that key", either);
	}

	// the rest of the page works without it
	[Fact]
	public async Task A_Log_That_Cannot_Be_Read_Is_Not_A_Failure()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (zone, _) = await AddWithAsync(fixture, "Hetzner");
		var editor = fixture.Editor with
		{
			Transfers = _ => R.Fail<ImmutableArray<TransferEntry>>("It is locked").AsTask(),
		};

		// Act
		var page = (await ZoneForms.SettingsAsync(zone.Id, editor, Ct)).AssertOk();

		// Assert
		Assert.Contains("It is locked", page.Setups[0].Refusal.AssertSome());
	}

	// a zone with one provider can't untick it, so this is the only way to replace a key that leaked
	[Theory]
	[InlineData("Hetzner", 0)]
	[InlineData("HurricaneElectric", 0)]
	[InlineData("Other", 1)] // only the name can ever be typed
	public async Task A_New_Key_Replaces_The_Old_One(string kind, int fields)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (zone, old) = await AddWithAsync(fixture, kind);

		// Act
		var form = (await ProviderSetups.KeyAsync(zone.Id, old.Provider.Id, fixture.Editor, Ct)).AssertOk();
		var saved = await NewKeyAsync(fixture, zone, "");
		var made = (await fixture.LoadAsync(zone.Id)).Providers[0].Key;
		var missing = await ProviderSetups.KeyAsync(zone.Id, old.Provider.Id + 1, fixture.Editor, Ct);

		// Assert
		Assert.Equal(fields, form.Fields.Length);
		Assert.Equal($"/zones/{zone.Id}/settings", Assert.IsType<Done<FormModel>>(saved.AssertOk()).Url); // it shows the key
		Assert.Equal($"/zones/{zone.Id}/settings", form.CancelUrl);
		Assert.Equal(32, Convert.FromBase64String(made.Secret.AssertSome()).Length);
		Assert.Contains($"key \"{made.Name}\" {{ algorithm hmac-sha256; secret \"{made.Secret.AssertSome()}\"; }};", fixture.ConfText());
		missing.AssertFailure().AssertKind(FailureKind.NotFound);

		// it may have leaked, so it is nowhere on disk
		Assert.All(
			Directory.GetFiles(fixture.Paths.Directory, "*", SearchOption.AllDirectories),
			x => Assert.DoesNotContain(old.Key.Secret.AssertSome(), File.ReadAllText(x)));
	}

	[Fact]
	public async Task Only_Another_Provider_Can_Choose_The_Name_And_It_Must_Be_Unused()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (zone, _) = await AddWithAsync(fixture, "Other");
		await ZoneForms.AddAsync(Values(("name", "example.org"), ("providers", "1")), fixture.Editor, Ct);
		var other = (await fixture.Editor.Zones(Ct)).AssertOk().Single(x => x.Id != zone.Id);

		// Act
		var saved = await NewKeyAsync(fixture, zone, " their-key ");
		var again = await NewKeyAsync(fixture, zone, "their-key");
		var used = await NewKeyAsync(fixture, other, "THEIR-key");
		var wrong = await NewKeyAsync(fixture, zone, "a\"b");

		// Assert
		Assert.IsType<Done<FormModel>>(saved.AssertOk());
		Assert.IsType<Done<FormModel>>(again.AssertOk());
		Assert.Equal("their-key", (await fixture.LoadAsync(zone.Id)).Providers[0].Key.Name);
		Assert.NotEmpty(Assert.IsType<Again<FormModel>>(used.AssertOk()).Page.Fields[0].Problems);
		Assert.NotEmpty(Assert.IsType<Again<FormModel>>(wrong.AssertOk()).Page.Problems);
	}

	[Fact]
	public async Task A_Zone_At_Hetzner_Needs_A_New_Key_When_The_Remote_Moves()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (zone, _) = await AddWithAsync(fixture, "Hetzner");
		var moved = fixture.Editor with { PrimaryAddress = IPAddress.Parse("203.0.113.5") };

		// Act
		var before = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk().Setups[0];
		var after = (await ZoneForms.SettingsAsync(zone.Id, moved, Ct)).AssertOk().Setups[0];

		// Assert
		Assert.NotEmpty(before.Steps[0].Values);
		Assert.True(after.Open);
		Assert.Contains("example.com.198.51.100.1", Assert.Single(after.Steps).Text);
	}

	// the command must let in what the provider uses now, and not what it was made with
	[Theory]
	[InlineData("Hetzner")]
	[InlineData("HurricaneElectric")]
	public async Task A_Known_Provider_With_A_New_Address_Must_Be_Let_In_By_Address(string kind)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		await ProviderPages.AddAsync(Values(("kind", kind)), fixture.Editor);
		var page = await AddZoneAsync(fixture);
		var provider = Assert.Single((await fixture.Editor.Providers(Ct)).AssertOk());
		(await fixture.PublishAsync(new EditProvider(
			provider.Id, x => x with { TransferIps = [.. x.TransferIps, IPAddress.Parse("192.0.2.9")] }))).AssertOk();

		// Act
		var zone = Assert.Single((await fixture.Editor.Zones(Ct)).AssertOk());
		var after = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk();

		// Assert
		Assert.DoesNotContain("192.0.2.9", page.Setups[0].Steps[0].Values[0].Value);
		var expected = provider.TransferIps.Append(IPAddress.Parse("192.0.2.9")).Concat(provider.NotifyIps).Distinct();
		Assert.Equal($"./rv provider {string.Join(',', expected)}", after.Setups[0].Steps[0].Values[0].Value);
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

		var unread = new List<Failure>();

		// Act
		var noFolder = await KeyImport.RunAsync(fixture.Settings, unread.Add, Ct);
		var before = (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk();
		Directory.CreateDirectory(fixture.Keys);
		await File.WriteAllTextAsync(
			Path.Combine(fixture.Keys, "old-key.key"),
			"key \"old-key\" {\n\talgorithm hmac-sha256;\n\tsecret \"b2xk+/==\";\n};\n",
			Ct);
		// one that can't be read must not stop the others
		var locked = Path.Combine(fixture.Keys, "a-locked.key");
		using var hold = new FileStream(locked, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
		var added = await KeyImport.RunAsync(fixture.Settings, unread.Add, Ct);
		var log = await fixture.SyncAsync();

		// Assert
		Assert.Equal((0, 1), (noFolder.AssertOk(), added.AssertOk()));
		Assert.Contains("old-key", Assert.Single(before.Setups[0].Steps).Text);
		Assert.Equal("Hetzner needs setting up:", before.Setups[0].Notice.AssertSome());
		Assert.Equal((true, false), (before.Setups[0].Open, before.Setups[0].UpToDate)); // although it still answers
		Assert.Single(unread);
		Assert.Empty(log);
		Assert.Contains("key \"old-key\" { algorithm hmac-sha256; secret \"b2xk+/==\"; };", fixture.ConfText());
	}

	private static EditorDeps WithLog(PublishFixture fixture, TransferEntry entry) =>
		fixture.Editor with { Transfers = _ => R.Wrap<ImmutableArray<TransferEntry>>([entry]).AsTask() };

	private static async Task<(Zone Zone, ZoneProvider Chosen)> AddWithAsync(PublishFixture fixture, string kind)
	{
		await ProviderPages.AddAsync(
			Values(("kind", kind), ("name", "Mine"), ("nameservers", "ns.example.net"), ("transfer-ips", "192.0.2.53")),
			fixture.Editor);
		await AddZoneAsync(fixture);
		var zone = Assert.Single((await fixture.Editor.Zones(Ct)).AssertOk());
		return (zone, zone.Providers[0]);
	}

	private static Task<Result<Submitted<FormModel>>> NewKeyAsync(PublishFixture fixture, Zone zone, string name) =>
		ProviderSetups.SaveKeyAsync(
			zone.Id, zone.Providers[0].Provider.Id, Values(("tsig-key", name)), fixture.Editor, Ct);

	private static async Task<SettingsPage> AddZoneAsync(PublishFixture fixture)
	{
		var provider = Assert.Single((await fixture.Editor.Providers(Ct)).AssertOk());
		var added = await ZoneForms.AddAsync(
			Values(("name", "example.com"), ("providers", $"{provider.Id}")), fixture.Editor, Ct);
		Assert.IsType<Done<FormModel>>(added.AssertOk());
		var zone = Assert.Single((await fixture.Editor.Zones(Ct)).AssertOk());
		return (await ZoneForms.SettingsAsync(zone.Id, fixture.Editor, Ct)).AssertOk();
	}

	private static FormValues Values(params (string Key, string Value)[] fields) =>
		new(fields.ToImmutableDictionary(x => x.Key, x => x.Value));
}

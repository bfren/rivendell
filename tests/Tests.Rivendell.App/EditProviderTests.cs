// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using Rivendell.Data;
using Rivendell.Domain;
using static Rivendell.App.Tests.PublishFixture;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.App.Tests;

/// <summary>
/// Changing a provider publishes every zone that uses it and that it changes, or changes nothing (#13, #136).
/// </summary>
public class EditProviderTests
{
	[Fact]
	public async Task Every_Zone_That_Uses_It_Is_Published_And_No_Other()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var com = await fixture.AddAsync("example.com");
		var org = await fixture.AddAsync("example.org");
		var other = await AddWithAsync(fixture, "example.net", await SaveAsync(fixture, FreeDns));
		var otherText = fixture.ZoneText("example.net");

		// Act
		var result = await fixture.PublishAsync(new EditProvider(com.Providers[0].Provider.Id, NewDetails));

		// Assert
		var published = result.AssertOk();
		published.NotReloaded.AssertNone();
		Assert.Equal(["example.com.", "example.org."], published.Zones.Select(x => x.Name.Value));
		foreach (var zone in new[] { com, org })
		{
			var saved = await fixture.LoadAsync(zone.Id);
			Assert.Equal(zone.Serial + 1, saved.Serial);
			Assert.Equal("ns9.example.net.", Assert.Single(saved.Providers[0].Provider.NsNames).Value);
			Assert.Equal(["provider", "import"], (await fixture.HistoryAsync(zone.Id)).Select(x => x.Reason));
			Assert.Equal(ZoneFile.Render(saved), fixture.ZoneText(zone.Name.Value.TrimEnd('.')));
		}

		Assert.Equal(other.Serial, (await fixture.LoadAsync(other.Id)).Serial);
		Assert.Equal(otherText, fixture.ZoneText("example.net"));
		Assert.Contains("also-notify { 192.0.2.9 key \"hetzner-xfr\"; };", fixture.ConfText());
		Assert.Equal(
			[
				"named-checkzone", "named-checkzone", "named-checkconf",
				"rndc reconfig", "rndc reload example.com", "rndc reload example.org",
			],
			fixture.Calls);
		Assert.Empty(await fixture.PendingAsync());
	}

	[Theory]
	[InlineData("example.org", "example.com.db")]
	[InlineData("zones.conf", "example.org.db, example.com.db")]
	[InlineData("commit", "zones.conf, example.org.db, example.com.db")]
	public async Task A_Failure_After_Files_Are_Swapped_In_Puts_Them_All_Back(string fails, string undone)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync("example.com");
		await fixture.AddAsync("example.org");
		var before = await fixture.StateAsync();
		var undos = new List<string>();
		var real = fixture.Deps;
		fixture.Deps = real with
		{
			PutZone = (name, text, ct) =>
				name.Value == fails + "." ? R.Fail("it is broken").AsTask<Bind.Swap>() : real.PutZone(name, text, ct),
			PutConf = (zones, ct) =>
				fails == "zones.conf" ? R.Fail("it is broken").AsTask<Bind.Swap>() : real.PutConf(zones, ct),
			Save = (f, ct) => real.Save(
				async tx => await f(tx) is Failure failure ? failure
					: fails == "commit" ? R.Fail("it is broken")
					: throw new InvalidOperationException("Nothing failed."),
				ct),
			Undo = swap =>
			{
				undos.Add(Path.GetFileName(swap.Path));
				return real.Undo(swap);
			},
		};

		// Act
		var result = await fixture.PublishAsync(new EditProvider(zone.Providers[0].Provider.Id, NewDetails));

		// Assert
		Assert.Equal("it is broken", result.AssertFailure().ToString());
		Assert.Equal(undone, string.Join(", ", undos));
		Assert.Equal(before, await fixture.StateAsync());
		Assert.DoesNotContain(fixture.Calls, x => x.StartsWith("rndc", StringComparison.Ordinal));
	}

	[Fact]
	public async Task One_Zone_With_Errors_Stops_Them_All_Before_Any_Tool_Runs()
	{
		// Arrange: example.com has another provider, so only example.org is left with no nameserver
		using var fixture = await PublishFixture.CreateAsync();
		var freeDns = await SaveAsync(fixture, FreeDns);
		var hetzner = await SaveAsync(fixture, Hetzner);
		await AddWithAsync(fixture, "example.com", hetzner, freeDns);
		await AddWithAsync(fixture, "example.org", hetzner);
		var before = await fixture.StateAsync();

		// Act
		var result = await fixture.PublishAsync(new EditProvider(hetzner.Id, x => x with { NsNames = [] }));

		// Assert
		var failure = result.AssertFailure();
		failure.AssertKind(FailureKind.Invalid);
		Assert.Contains("example.org.", failure.ToString());
		Assert.Empty(fixture.Calls);
		Assert.Equal(before, await fixture.StateAsync());
	}

	[Fact]
	public async Task One_Zone_That_Cannot_Be_Reloaded_Does_Not_Hold_Up_The_Others()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync("example.com");
		await fixture.AddAsync("example.org");
		var real = fixture.Deps;
		fixture.Deps = real with
		{
			Reload = (name, ct) =>
				name == zone.Name ? R.Fail("it is broken").AsTask<bool>() : real.Reload(name, ct),
		};

		// Act
		var result = await fixture.PublishAsync(new EditProvider(zone.Providers[0].Provider.Id, NewDetails));

		// Assert
		Assert.Equal("it is broken", result.AssertOk().NotReloaded.AssertSome().ToString());
		Assert.Contains("rndc reload example.org", fixture.Calls);
		Assert.Equal(["example.com."], await fixture.PendingAsync());
	}

	[Fact]
	public async Task A_Provider_That_No_Zone_Uses_Is_Only_Saved()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		await fixture.AddAsync();
		var freeDns = await SaveAsync(fixture, FreeDns);

		// Act: the ID it returns is ignored, so this can't add a provider or change another
		var result = await fixture.PublishAsync(
			new EditProvider(freeDns.Id, x => x with { Id = 0, Name = "1984 FreeDNS" }));

		// Assert
		Assert.Empty(result.AssertOk().Zones);
		Assert.Empty(fixture.Calls);
		Assert.Equal(["1984 FreeDNS", "Hetzner"], (await ProvidersAsync(fixture)).Select(x => x.Name));
	}

	[Fact]
	public async Task A_Change_That_Fails_Or_A_Provider_That_Does_Not_Exist_Changes_Nothing()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var before = await fixture.StateAsync();
		var id = zone.Providers[0].Provider.Id;

		// Act
		var refused = await fixture.PublishAsync(new EditProvider(id, _ => R.Fail("no")));
		var missing = await fixture.PublishAsync(new EditProvider(id + 1, x => x));

		// Assert
		refused.AssertFailure();
		missing.AssertFailure().AssertKind(FailureKind.NotFound);
		Assert.Equal(before, await fixture.StateAsync());
	}

	[Fact]
	public async Task A_New_Name_Or_Transfer_Address_Publishes_Nothing()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var (zoneText, confText) = (fixture.ZoneText(), fixture.ConfText());

		// Act
		var result = await fixture.PublishAsync(new EditProvider(
			zone.Providers[0].Provider.Id,
			x => x with { Name = "Another", TransferIps = [IPAddress.Parse("192.0.2.9")] }));

		// Assert
		Assert.Equal("Another", result.AssertOk().Zones[0].Providers[0].Provider.Name);
		Assert.Equal("Another", Assert.Single(await ProvidersAsync(fixture)).Name);
		Assert.Empty(fixture.Calls);
		await fixture.AssertUnchangedAsync(zone, zoneText, confText);
	}

	[Fact]
	public async Task A_New_Notify_Address_Changes_Only_The_Configuration()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var zoneText = fixture.ZoneText();

		// Act
		var result = await fixture.PublishAsync(new EditProvider(zone.Providers[0].Provider.Id, NewNotifyIp));

		// Assert
		result.AssertOk().NotReloaded.AssertNone();
		Assert.Contains("also-notify { 192.0.2.9 key \"hetzner-xfr\"; };", fixture.ConfText());
		Assert.Equal(["named-checkconf", "rndc reconfig", "rndc notify example.com"], fixture.Calls);
		await fixture.AssertUnchangedAsync(zone, zoneText, fixture.ConfText());
	}

	// zones.conf is right by then, so only the pending list can say that BIND has not read it, or that a provider that
	// missed a change has not been notified at its new address
	[Theory]
	[InlineData("rndc reconfig")]
	[InlineData("rndc notify")]
	public async Task A_Configuration_That_Bind_Has_Not_Acted_On_Is_Tried_Again(string command)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		fixture.Broken.Add(command);

		// Act
		var result = await fixture.PublishAsync(new EditProvider(zone.Providers[0].Provider.Id, NewNotifyIp));
		var pending = await fixture.PendingAsync();
		fixture.Broken.Clear();
		fixture.Calls.Clear();
		var log = await fixture.SyncAsync();

		// Assert
		result.AssertOk().NotReloaded.AssertSome();
		Assert.Equal(["example.com."], pending);
		Assert.Empty(log);
		Assert.Equal(["rndc reconfig", "rndc reload example.com", "rndc notify example.com"], fixture.Calls);
		Assert.Empty(await fixture.PendingAsync());
	}

	// reading zones.conf doesn't make BIND read a zone file that it has not been told about
	[Fact]
	public async Task A_Pending_Zone_Stays_Pending_When_Only_The_Configuration_Changes()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		await fixture.AddAsync("example.org");
		fixture.Broken.Add("rndc reload");
		(await fixture.PublishAsync(SetAddress(zone, "192.0.2.2"))).AssertOk().NotReloaded.AssertSome();
		fixture.Broken.Clear();

		// Act
		(await fixture.PublishAsync(new EditProvider(zone.Providers[0].Provider.Id, NewNotifyIp))).AssertOk();

		// Assert
		Assert.Equal(["example.com."], await fixture.PendingAsync());
	}

	// in both directions, each zone gets a new serial, so that a provider that wasn't changed to match is out of date
	[Fact]
	public async Task Turning_TSIG_Off_Removes_The_Keys_And_Turning_It_On_Makes_New_Ones()
	{
		// Arrange: another provider without a key must not hide that this one lost its own
		using var fixture = await PublishFixture.CreateAsync();
		var keyless = await SaveAsync(fixture, FreeDns with { SupportsTsig = false });
		var mine = await SaveAsync(fixture, Hetzner with { Kind = ProviderKind.Other });
		var com = await AddWithAsync(fixture, "example.com", keyless, mine);
		var org = await AddWithAsync(fixture, "example.org", mine);

		// Act
		(await fixture.PublishAsync(new EditProvider(mine.Id, x => x with { SupportsTsig = false }))).AssertOk();
		Zone[] off = [await fixture.LoadAsync(com.Id), await fixture.LoadAsync(org.Id)];
		var offText = fixture.ConfText();
		(await fixture.PublishAsync(new EditProvider(mine.Id, x => x with { SupportsTsig = true }))).AssertOk();
		Zone[] on = [await fixture.LoadAsync(com.Id), await fixture.LoadAsync(org.Id)];

		// Assert
		Assert.Equal(TsigKey.NotMade, com.Providers[0].Key);
		Assert.All(off.SelectMany(x => x.Providers), x => Assert.Equal(TsigKey.NotMade, x.Key));
		Assert.DoesNotContain("key \"", offText);
		Assert.Contains("allow-transfer { 213.239.242.238; };", offText);
		Assert.Equal([com.Serial + 1, org.Serial + 1], off.Select(x => x.Serial));
		Assert.Equal([com.Serial + 2, org.Serial + 2], on.Select(x => x.Serial));
		var keys = on.Select(x => x.Providers[^1].Key).ToArray();
		Assert.All(keys, x => x.Secret.AssertSome());
		Assert.NotEqual(keys[0], keys[1]);
		Assert.NotEqual(com.Providers[1].Key, keys[0]);
	}

	private static Result<Provider> NewNotifyIp(Provider provider) =>
		provider with { NotifyIps = [IPAddress.Parse("192.0.2.9")] };

	// changes both the zone files and zones.conf
	private static Result<Provider> NewDetails(Provider provider) =>
		provider with { NsNames = [Name("ns9.example.net")], NotifyIps = [IPAddress.Parse("192.0.2.9")] };

	private static async Task<Provider> SaveAsync(PublishFixture fixture, Provider provider) =>
		(await fixture.WriteAsync(tx => ProviderStore.SaveAsync(tx, provider with { Id = 0 }, Ct))).AssertOk();

	private static async Task<IEnumerable<Provider>> ProvidersAsync(PublishFixture fixture) =>
		(await Db.ReadAsync(fixture.Database, tx => ProviderStore.AllAsync(tx, Ct), Ct)).AssertOk();

	private static async Task<Zone> AddWithAsync(PublishFixture fixture, string name, params Provider[] providers)
	{
		var add = await fixture.NewZoneAsync(name);
		var zone = add.Zone with { Providers = [.. providers.Select(x => Use(x))] };
		var published = (await fixture.PublishAsync(add with { Zone = zone })).AssertOk();
		fixture.Calls.Clear();
		return published.Zones[0];
	}
}

// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Data;
using Rivendell.Domain;
using static Rivendell.App.Tests.PublishFixture;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.App.Tests;

public class PublishTests
{
	[Fact]
	public async Task Adding_A_Zone_Writes_Both_Files_Then_Tells_Bind()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();

		// Act
		var result = await fixture.PublishAsync(await fixture.NewZoneAsync());

		// Assert
		var published = result.AssertOk();
		published.NotReloaded.AssertNone();
		Assert.Equal(2026121900u, published.Zones[0].Serial);
		Assert.Equal(ZoneFile.Render(await fixture.LoadAsync(published.Zones[0].Id)), fixture.ZoneText());
		Assert.Contains("zone \"example.com\"", fixture.ConfText());
		Assert.Equal(
			["named-checkzone", "named-checkconf", "rndc reconfig", "rndc reload example.com"],
			fixture.Calls);
		Assert.Empty(await fixture.PendingAsync());
		var snapshot = Assert.Single(await fixture.HistoryAsync(published.Zones[0].Id));
		Assert.Equal((2026121900u, "import"), (snapshot.Serial, snapshot.Reason));
	}

	[Fact]
	public async Task Changing_Only_Records_Does_Not_Touch_The_Configuration()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();

		// Act
		var result = await fixture.PublishAsync(SetAddress(zone, "192.0.2.2"));

		// Assert
		Assert.Equal(zone.Serial + 1, result.AssertOk().Zones[0].Serial);
		Assert.Contains("www 3600 IN A 192.0.2.2\n", fixture.ZoneText());
		Assert.Equal(["named-checkzone", "rndc reload example.com"], fixture.Calls);
	}

	[Fact]
	public async Task Changing_The_Providers_Rewrites_The_Configuration()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var other = (await fixture.WriteAsync(tx => ProviderStore.SaveAsync(tx, FreeDns with { Id = 0 }, Ct)))
			.AssertOk();

		// Act
		var result = await fixture.PublishAsync(
			new EditZone(zone.Id, x => x with { Providers = [.. x.Providers, new(other, TsigKey.NotMade)] }, PublishReason.Edit));

		// Assert
		// the new provider's key is made with the change, and the other keeps its own
		var keys = result.AssertOk().Zones[0].Providers.Select(x => x.Key).ToArray();
		Assert.Equal(zone.Providers[0].Key, keys[0]);
		Assert.Matches("^[0-9a-f-]{36}\\.example\\.com$", keys[1].Name);
		Assert.Equal(32, Convert.FromBase64String(keys[1].Secret.AssertSome()).Length);
		Assert.Contains(
			$"key \"{keys[1].Name}\" {{ algorithm hmac-sha256; secret \"{keys[1].Secret.AssertSome()}\"; }};\n",
			fixture.ConfText());
		Assert.Contains($"allow-transfer {{ key \"hetzner-xfr\"; key \"{keys[1].Name}\"; }};", fixture.ConfText());
		Assert.Contains("IN NS ns0.1984.is.\n", fixture.ZoneText());
		Assert.Contains("rndc reconfig", fixture.Calls);
	}

	[Fact]
	public async Task A_Key_That_Can_Not_Be_Made_Stops_The_Change()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var (zoneText, confText) = (fixture.ZoneText(), fixture.ConfText());
		var other = (await fixture.WriteAsync(tx => ProviderStore.SaveAsync(tx, FreeDns with { Id = 0 }, Ct)))
			.AssertOk();
		fixture.Deps = fixture.Deps with { MakeKey = (_, _) => R.Fail("no key") };

		// Act
		var result = await fixture.PublishAsync(new EditZone(
			zone.Id, x => x with { Providers = [.. x.Providers, new(other, TsigKey.NotMade)] }, PublishReason.Edit));

		// Assert
		Assert.Equal("no key", result.AssertFailure().ToString());
		await fixture.AssertUnchangedAsync(zone, zoneText, confText);
	}

	[Fact]
	public async Task An_Old_Copy_Of_A_Provider_Is_Not_Published()
	{
		// Arrange: whoever asks for the change loaded the provider before it got its new nameserver
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var old = zone.Providers[0];
		(await fixture.PublishAsync(new EditProvider(old.Provider.Id, x => x with { NsNames = [Name("ns9.example.net")] })))
			.AssertOk();

		// Act
		var edited = await fixture.PublishAsync(
			new EditZone(zone.Id, x => x with { Providers = [old] }, PublishReason.Edit));
		var add = await fixture.NewZoneAsync("example.org");
		var added = await fixture.PublishAsync(add with { Zone = add.Zone with { Providers = [old] } });

		// Assert
		edited.AssertOk();
		added.AssertOk();
		Assert.Contains("IN NS ns9.example.net.\n", fixture.ZoneText());
		Assert.Contains("IN NS ns9.example.net.\n", fixture.ZoneText("example.org"));
	}

	[Fact]
	public async Task Removing_A_Zone_Deletes_Its_Files_Once_Bind_Has_Dropped_It()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var kept = await fixture.AddAsync("example.org");
		var path = fixture.Paths.ZonePath(zone.Name);
		await File.WriteAllTextAsync(path + ".signed", "", Ct);
		fixture.Deps = fixture.Deps with
		{
			Reconfig = ct =>
			{
				Assert.True(File.Exists(path));
				return R.True.AsTask();
			},
		};

		// Act
		var result = await fixture.PublishAsync(new RemoveZone(zone.Id));

		// Assert
		result.AssertOk().NotReloaded.AssertNone();
		Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "example.com*"));
		Assert.True(File.Exists(fixture.Paths.ZonePath(kept.Name)));
		Assert.DoesNotContain("example.com\"", fixture.ConfText());
		Assert.Empty(await fixture.PendingAsync());
	}

	[Fact]
	public async Task A_Zone_With_Errors_Is_Refused_Before_Any_Tool_Runs()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var (zoneText, confText) = (fixture.ZoneText(), fixture.ConfText());

		// Act
		var result = await fixture.PublishAsync(
			new EditZone(zone.Id, x => x with { Providers = [] }, PublishReason.Edit));

		// Assert
		result.AssertFailure().AssertKind(FailureKind.Invalid);
		Assert.Empty(fixture.Calls);
		await fixture.AssertUnchangedAsync(zone, zoneText, confText);
	}

	[Fact]
	public async Task A_Change_That_Fails_Or_Throws_Or_Renames_Changes_Nothing()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var (zoneText, confText) = (fixture.ZoneText(), fixture.ConfText());
		Func<Zone, Result<Zone>>[] changes =
		[
			_ => R.Fail("no"),
			_ => throw new InvalidOperationException("no"),
			x => x with { Name = Name("example.net") },
		];

		foreach (var change in changes)
		{
			// Act
			var result = await fixture.PublishAsync(new EditZone(zone.Id, change, PublishReason.Edit));

			// Assert
			result.AssertFailure();
			await fixture.AssertUnchangedAsync(zone, zoneText, confText);
		}
	}

	[Theory]
	[InlineData("named-checkzone")]
	[InlineData("named-checkconf")]
	public async Task A_Failed_Check_Changes_Nothing_And_Returns_The_Output(string tool)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var (zoneText, confText) = (fixture.ZoneText(), fixture.ConfText());
		fixture.Broken.Add(tool);

		// Act: a new address changes zones.conf, so both checks run
		var provider = zone.Providers[0].Provider with { NotifyIps = [] };
		(await fixture.WriteAsync(tx => ProviderStore.SaveAsync(tx, provider, Ct))).AssertOk();
		var result = await fixture.PublishAsync(SetAddress(zone, "192.0.2.2"));

		// Assert
		Assert.Contains("it is broken", result.AssertFailure().ToString());
		Assert.DoesNotContain(fixture.Calls, x => x.StartsWith("rndc", StringComparison.Ordinal));
		await fixture.AssertUnchangedAsync(zone, zoneText, confText);
	}

	[Fact]
	public async Task A_Failed_Commit_Puts_Both_Files_Back()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var (zoneText, confText) = (fixture.ZoneText(), fixture.ConfText());
		var provider = zone.Providers[0].Provider with { NotifyIps = [] };
		(await fixture.WriteAsync(tx => ProviderStore.SaveAsync(tx, provider, Ct))).AssertOk();
		var swapped = "";
		fixture.Deps = fixture.Deps with
		{
			Save = (f, ct) => fixture.WriteAsync(async tx =>
			{
				(await f(tx)).AssertOk();
				swapped = fixture.ZoneText();
				return (Result<Saved>)R.Fail("the disk is full");
			}),
		};

		// Act
		var result = await fixture.PublishAsync(SetAddress(zone, "192.0.2.2"));

		// Assert
		Assert.Contains("the disk is full", result.AssertFailure().ToString());
		Assert.Contains("192.0.2.2", swapped);
		Assert.DoesNotContain(fixture.Calls, x => x.StartsWith("rndc", StringComparison.Ordinal));
		await fixture.AssertUnchangedAsync(zone, zoneText, confText);
	}

	[Fact]
	public async Task A_Failed_Add_Leaves_No_Zone_File()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		fixture.Broken.Add("named-checkconf");

		// Act
		var result = await fixture.PublishAsync(await fixture.NewZoneAsync());

		// Assert
		result.AssertFailure();
		Assert.False(File.Exists(fixture.Paths.ZonePath(ExampleCom)));
		Assert.Empty((await fixture.Deps.Zones(Ct)).AssertOk());
	}

	[Theory]
	[InlineData("rndc reconfig")]
	[InlineData("rndc reload")]
	public async Task When_Bind_Cannot_Be_Told_The_Change_Is_Kept_And_Pending(string command)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		fixture.Broken.Add(command);

		// Act
		var result = await fixture.PublishAsync(await fixture.NewZoneAsync());

		// Assert
		var published = result.AssertOk();
		Assert.Contains("it is broken", published.NotReloaded.AssertSome().ToString());
		Assert.Equal(["example.com."], await fixture.PendingAsync());
		Assert.Single(await fixture.HistoryAsync(published.Zones[0].Id));
	}

	[Fact]
	public async Task The_Serial_Follows_The_Stored_One_Whatever_The_Change_Returns()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();

		// Act
		var result = await fixture.PublishAsync(
			new EditZone(zone.Id, x => x with { Serial = 1, DefaultTtl = 300 }, PublishReason.Restore));

		// Assert
		Assert.Equal(zone.Serial + 1, result.AssertOk().Zones[0].Serial);
	}

	// a new serial makes every provider copy a zone that is the same as the one it has (#136)
	[Theory]
	[InlineData("a comment")]
	[InlineData(null)]
	public async Task A_Change_That_Is_Not_In_The_Zone_File_Is_Saved_But_Not_Published(string? comment)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var (zoneText, confText) = (fixture.ZoneText(), fixture.ConfText());

		// Act
		var result = await fixture.PublishAsync(SetComment(zone, comment));

		// Assert
		var published = result.AssertOk();
		published.NotReloaded.AssertNone();
		Assert.Equal(zone.Serial, published.Zones[0].Serial);
		Assert.Equal(M.Wrap(comment), (await fixture.LoadAsync(zone.Id)).Records[0].Comment);
		Assert.Empty(fixture.Calls);
		await fixture.AssertUnchangedAsync(zone, zoneText, confText);
	}

	// or restoring the latest version later would bring the old comments back (#136)
	[Fact]
	public async Task A_Saved_Comment_Is_In_The_Latest_Version_And_No_Other()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		(await fixture.PublishAsync(SetAddress(zone, "192.0.2.2"))).AssertOk();

		// Act
		(await fixture.PublishAsync(SetComment(zone, "a comment"))).AssertOk();

		// Assert
		var comments = new List<Maybe<string>>();
		foreach (var version in await fixture.HistoryAsync(zone.Id))
		{
			var content = await fixture.Editor.Snapshot(zone.Id, version.Id, Ct);
			comments.Add(content.AssertOk().Records[0].Comment);
		}

		Assert.Equal(["a comment", M.None], comments);
	}

	[Fact]
	public async Task A_Pending_Zone_Stays_Pending_When_A_Comment_Is_Saved()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		fixture.Broken.Add("rndc reload");
		(await fixture.PublishAsync(SetAddress(zone, "192.0.2.2"))).AssertOk().NotReloaded.AssertSome();
		fixture.Broken.Clear();
		fixture.Calls.Clear();

		// Act
		(await fixture.PublishAsync(SetComment(zone, "a comment"))).AssertOk();

		// Assert
		Assert.Empty(fixture.Calls);
		Assert.Equal(["example.com."], await fixture.PendingAsync());
	}

	// it is only in zones.conf, but without a new serial a provider that still has the old key would look up to date
	// until the next change failed to reach it (#136)
	[Fact]
	public async Task A_New_Key_Is_Published_Although_The_Zone_File_Is_The_Same()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();

		// Act
		var result = await fixture.PublishAsync(new EditZone(
			zone.Id, x => x with { Providers = [x.Providers[0] with { Key = TsigKey.NotMade }] }, PublishReason.Edit));

		// Assert
		var saved = result.AssertOk().Zones[0];
		Assert.NotEqual(zone.Providers[0].Key, saved.Providers[0].Key);
		Assert.Equal(zone.Serial + 1, saved.Serial);
		Assert.Equal(2, (await fixture.HistoryAsync(zone.Id)).Count());
		Assert.Equal(
			["named-checkzone", "named-checkconf", "rndc reconfig", "rndc reload example.com"],
			fixture.Calls);
	}

	private static EditZone SetComment(Zone zone, string? comment) =>
		new(
			zone.Id,
			x => x with { Records = [x.Records[0] with { Comment = M.Wrap(comment) }] },
			PublishReason.Edit);
}

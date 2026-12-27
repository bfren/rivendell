// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Data;
using Rivendell.Domain;
using static Rivendell.App.Tests.PublishFixture;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.App.Tests;

/// <summary>
/// Deleting a provider takes it off every zone that uses it and publishes them, or changes nothing (#228).
/// </summary>
public class DeleteProviderTests
{
	[Fact]
	public async Task It_Is_Taken_Off_Every_Zone_That_Uses_It_And_Those_Are_Published()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (hetzner, freeDns) = (await SaveAsync(fixture, Hetzner), await SaveAsync(fixture, FreeDns));
		var both = await AddWithAsync(fixture, "example.com", hetzner, freeDns);
		var other = await AddWithAsync(fixture, "example.org", freeDns);

		// Act
		var result = await fixture.PublishAsync(new DeleteProvider(hetzner.Id));

		// Assert
		result.AssertOk().NotReloaded.AssertNone();
		var saved = await fixture.LoadAsync(both.Id);
		Assert.Equal([freeDns.Id], saved.Providers.Select(x => x.Provider.Id));
		Assert.Equal(both.Providers[1].Key, saved.Providers[0].Key);
		Assert.Equal(both.Serial + 1, saved.Serial);
		Assert.Equal(ZoneFile.Render(saved), fixture.ZoneText());
		Assert.DoesNotContain(hetzner.NsNames[0].Value, fixture.ZoneText());
		Assert.DoesNotContain("hetzner-xfr", fixture.ConfText());
		Assert.Equal(other.Serial, (await fixture.LoadAsync(other.Id)).Serial);
		Assert.Equal([freeDns.Id], (await fixture.Editor.Providers(Ct)).AssertOk().Select(x => x.Id));
		Assert.Equal(
			["named-checkzone", "named-checkconf", "rndc reconfig", "rndc reload example.com"], fixture.Calls);
		Assert.Empty(await fixture.PendingAsync());
	}

	[Fact]
	public async Task It_Is_Refused_If_It_Is_The_Only_Provider_Or_The_Only_One_Of_Any_Zone()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var hetzner = await SaveAsync(fixture, Hetzner);
		var last = await fixture.PublishAsync(new DeleteProvider(hetzner.Id));
		var freeDns = await SaveAsync(fixture, FreeDns);
		await AddWithAsync(fixture, "example.com", hetzner);
		await AddWithAsync(fixture, "example.net", hetzner, freeDns);
		await AddWithAsync(fixture, "example.org", hetzner);
		var before = await fixture.StateAsync();

		// Act
		var only = await fixture.PublishAsync(new DeleteProvider(hetzner.Id));
		var missing = await fixture.PublishAsync(new DeleteProvider(99));

		// Assert
		Assert.Contains("is the only provider", last.AssertFailure().ToString());
		Assert.Contains(
			"no other provider with a nameserver: example.com, example.org.", only.AssertFailure().ToString());
		missing.AssertFailure().AssertKind(FailureKind.NotFound);
		Assert.Empty(fixture.Calls);
		Assert.Equal(before, await fixture.StateAsync());
	}

	// the files are in place by the time that the provider itself is deleted
	[Fact]
	public async Task A_Failure_After_The_Files_Are_Swapped_In_Puts_Everything_Back()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (hetzner, freeDns) = (await SaveAsync(fixture, Hetzner), await SaveAsync(fixture, FreeDns));
		await AddWithAsync(fixture, "example.com", hetzner, freeDns);
		var before = await fixture.StateAsync();
		var real = fixture.Deps;
		fixture.Deps = real with
		{
			Save = (f, ct) => real.Save(
				async tx => await f(tx) is Failure failure ? failure : R.Fail("it is broken"), ct),
		};

		// Act
		var result = await fixture.PublishAsync(new DeleteProvider(hetzner.Id));

		// Assert
		Assert.Equal("it is broken", result.AssertFailure().ToString());
		Assert.Equal(before, await fixture.StateAsync());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task The_Form_Says_What_To_Do_And_Must_Be_Ticked(bool supportsTsig)
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var hetzner = await SaveAsync(fixture, Hetzner);
		var freeDns = await SaveAsync(
			fixture,
			FreeDns with { TransferIps = [hetzner.TransferIps[0]], SupportsTsig = supportsTsig }); // shares its address
		var zone = await AddWithAsync(fixture, "example.com", hetzner, freeDns);

		// Act
		var edit = (await ProviderPages.EditAsync(freeDns.Id, FormValues.Empty, fixture.Editor, Ct)).AssertOk();
		var form = (await ProviderPages.DeletionAsync(freeDns.Id, fixture.Editor, Ct)).AssertOk();
		var unticked = (await ProviderPages.DeleteAsync(freeDns.Id, FormValues.Empty, fixture.Editor, Ct)).AssertOk();
		var untouched = await fixture.LoadAsync(zone.Id);
		var ticked = (await ProviderPages.DeleteAsync(
			freeDns.Id, new(FormValues.Empty.Values.Add("gone", "yes")), fixture.Editor, Ct)).AssertOk();

		// Assert
		Assert.Equal(new FormLink("Delete", $"/providers/{freeDns.Id}/delete", Danger: true), edit.More.AssertSome());
		Assert.Contains("These zones use 1984: example.com.", form.Warnings[0]);
		Assert.DoesNotContain(hetzner.TransferIps[0].ToString(), form.Warnings[1]); // Hetzner still needs it
		Assert.Equal(supportsTsig, form.Warnings[1].Contains("keys"));
		Assert.Single(Assert.Single(Assert.IsType<Again<FormModel>>(unticked).Page.Fields).Problems);
		Assert.Equal(2, untouched.Providers.Length);
		var done = Assert.IsType<Done<FormModel>>(ticked);
		Assert.Equal(("/providers", "Deleted"), (done.Url, done.Message));
		Assert.Single((await fixture.LoadAsync(zone.Id)).Providers);
	}

	[Fact]
	public async Task A_Provider_That_No_Zone_Uses_Has_Nothing_To_Tick()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (hetzner, _) = (await SaveAsync(fixture, Hetzner), await SaveAsync(fixture, FreeDns));

		// Act
		var form = (await ProviderPages.DeletionAsync(hetzner.Id, fixture.Editor, Ct)).AssertOk();
		var deleted = (await ProviderPages.DeleteAsync(hetzner.Id, FormValues.Empty, fixture.Editor, Ct)).AssertOk();

		// Assert
		Assert.Empty(form.Fields);
		Assert.Contains($"SECONDARIES in .env in Rivendell's folder, if they are there: {hetzner.TransferIps[0]}",
			Assert.Single(form.Warnings));
		Assert.Contains("before you delete them", form.Warnings[0]); // it may have been taken off one just now
		Assert.IsType<Done<FormModel>>(deleted);
		Assert.Empty(fixture.Calls);
	}

	// or someone would change the registrar first, and only then be refused
	[Fact]
	public async Task A_Provider_That_Cannot_Be_Deleted_Says_So_Before_Anything_Is_Done()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var id = zone.Providers[0].Provider.Id;

		// Act
		var lastEdit = (await ProviderPages.EditAsync(id, FormValues.Empty, fixture.Editor, Ct)).AssertOk();
		var last = (await ProviderPages.DeletionAsync(id, fixture.Editor, Ct)).AssertOk();
		await SaveAsync(fixture, FreeDns);
		var only = (await ProviderPages.DeletionAsync(id, fixture.Editor, Ct)).AssertOk();
		var sent = (await ProviderPages.DeleteAsync(id, FormValues.Empty, fixture.Editor, Ct)).AssertOk();

		// Assert
		Assert.Equal($"/providers/{id}/delete", lastEdit.More.AssertSome().Url); // which says why
		Assert.Contains("is the only provider", Assert.Single(last.Problems));
		Assert.Contains("example.com", Assert.Single(only.Problems));
		Assert.All([last, only], x => Assert.Equal((0, 0, ""), (x.Fields.Length, x.Warnings.Length, x.Submit)));
		Assert.Equal(only.Problems, Assert.IsType<Again<FormModel>>(sent).Page.Problems);
	}

	// a provider can be saved with no nameservers, and a zone with only those can't be published
	[Fact]
	public async Task Another_Provider_With_No_Nameservers_Is_Not_Enough()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var hetzner = await SaveAsync(fixture, Hetzner);
		var bare = await SaveAsync(fixture, FreeDns with { NsNames = [] });
		await AddWithAsync(fixture, "example.com", hetzner, bare);

		// Act
		var form = (await ProviderPages.DeletionAsync(hetzner.Id, fixture.Editor, Ct)).AssertOk();

		// Assert
		Assert.Contains("example.com", Assert.Single(form.Problems));
	}

	// a zone whose only nameservers left were unticked would have no NS records (#249)
	[Fact]
	public async Task Another_Provider_Whose_Nameservers_Are_All_Left_Out_Is_Not_Enough()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var (hetzner, freeDns) = (await SaveAsync(fixture, Hetzner), await SaveAsync(fixture, FreeDns));
		var zone = await AddWithAsync(fixture, "example.com", hetzner, freeDns);
		(await fixture.PublishAsync(new EditZone(
			zone.Id,
			x => x with { Providers = [x.Providers[0], x.Providers[1] with { Omitted = freeDns.NsNames }] },
			PublishReason.Edit))).AssertOk();

		// Act
		var result = await fixture.PublishAsync(new DeleteProvider(hetzner.Id));

		// Assert
		Assert.Contains("no other provider with a nameserver: example.com.", result.AssertFailure().ToString());
	}

	private static async Task<Provider> SaveAsync(PublishFixture fixture, Provider provider) =>
		(await fixture.WriteAsync(tx => ProviderStore.SaveAsync(tx, provider with { Id = 0 }, Ct))).AssertOk();

	private static async Task<Zone> AddWithAsync(PublishFixture fixture, string name, params Provider[] providers)
	{
		var add = await fixture.NewZoneAsync(name);
		var zone = add.Zone with { Providers = [.. providers.Select(x => Use(x))] };
		var published = (await fixture.PublishAsync(add with { Zone = zone })).AssertOk();
		fixture.Calls.Clear();
		return published.Zones[0];
	}
}

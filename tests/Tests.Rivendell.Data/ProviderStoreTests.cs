// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using Rivendell.Domain;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Data.Tests;

public class ProviderStoreTests
{
	// or an old browser tab could change or delete the new one (#228)
	[Fact]
	public async Task The_Id_Of_A_Deleted_Provider_Is_Never_Used_Again()
	{
		using var db = await TestDb.CreateAsync();
		var hetzner = Hetzner with { Id = 0 };
		var first = (await db.WriteAsync(tx => ProviderStore.SaveAsync(tx, hetzner, TestDb.Ct))).AssertOk();
		(await db.WriteAsync(tx => ProviderStore.DeleteAsync(tx, first.Id, TestDb.Ct))).AssertOk();

		var second = (await db.WriteAsync(tx => ProviderStore.SaveAsync(tx, hetzner, TestDb.Ct))).AssertOk();
		var again = await db.WriteAsync(tx => ProviderStore.DeleteAsync(tx, first.Id, TestDb.Ct));

		Assert.NotEqual(first.Id, second.Id);
		again.AssertFailure().AssertKind(FailureKind.NotFound);
	}

	[Fact]
	public async Task A_Provider_That_A_Zone_Uses_Is_Not_Deleted()
	{
		using var db = await TestDb.CreateAsync();
		var zone = await db.AddAsync(With());
		var id = zone.Providers[0].Provider.Id;

		var result = await db.WriteAsync(tx => ProviderStore.DeleteAsync(tx, id, TestDb.Ct));

		result.AssertFailure();
		Assert.Equal(id, (await db.LoadAsync(zone.Id)).Providers[0].Provider.Id);
	}

	[Fact]
	public async Task Providers_Round_Trip_In_Order_Of_Name()
	{
		using var db = await TestDb.CreateAsync();
		var hetzner = await SaveAsync(db, Hetzner with { Id = 0, NsAddresses = [IPAddress.Parse("2001:db8::1")] });
		var freeDns = await SaveAsync(db, FreeDns with { Id = 0 });

		var all = (await db.ReadAsync(tx => ProviderStore.AllAsync(tx, TestDb.Ct))).AssertOk();

		Assert.Collection(all, x => AssertSame(freeDns, x), x => AssertSame(hetzner, x));
		AssertSame(Hetzner with { Id = hetzner.Id, NsAddresses = [IPAddress.Parse("2001:db8::1")] }, hetzner);
	}

	[Fact]
	public async Task Saving_Again_Changes_The_Provider()
	{
		using var db = await TestDb.CreateAsync();
		var saved = await SaveAsync(db, Hetzner with { Id = 0 });

		var changed = saved with
		{
			Name = "Hetzner DNS",
			TransferIps = [],
			Kind = ProviderKind.HurricaneElectric,
			SupportsTsig = false,
		};
		await SaveAsync(db, changed);

		var all = (await db.ReadAsync(tx => ProviderStore.AllAsync(tx, TestDb.Ct))).AssertOk();
		AssertSame(changed, Assert.Single(all));
	}

	[Fact]
	public async Task Every_Known_Provider_Can_Be_Saved()
	{
		using var db = await TestDb.CreateAsync();

		foreach (var known in KnownProviders.All)
		{
			var saved = await SaveAsync(db, known);
			var loaded = await db.ReadAsync(tx => ProviderStore.LoadAsync(tx, saved.Id, TestDb.Ct));
			AssertSame(known with { Id = saved.Id }, loaded.AssertOk());
		}
	}

	[Fact]
	public async Task One_Provider_Is_Loaded_By_Id()
	{
		using var db = await TestDb.CreateAsync();
		await SaveAsync(db, Hetzner with { Id = 0 });
		var freeDns = await SaveAsync(db, FreeDns with { Id = 0 });

		var loaded = await db.ReadAsync(tx => ProviderStore.LoadAsync(tx, freeDns.Id, TestDb.Ct));
		var missing = await db.ReadAsync(tx => ProviderStore.LoadAsync(tx, freeDns.Id + 1, TestDb.Ct));

		AssertSame(freeDns, loaded.AssertOk());
		missing.AssertFailure().AssertKind(FailureKind.NotFound);
	}

	[Fact]
	public async Task Two_Providers_Cannot_Have_The_Same_Name()
	{
		using var db = await TestDb.CreateAsync();
		await SaveAsync(db, Hetzner with { Id = 0 });

		var copy = Hetzner with { Id = 0 };
		var result = await db.WriteAsync(tx => ProviderStore.SaveAsync(tx, copy, TestDb.Ct));

		result.AssertFailure().AssertKind(FailureKind.Conflict);
	}

	[Fact]
	public async Task A_Provider_That_Does_Not_Exist_Is_Not_Found()
	{
		using var db = await TestDb.CreateAsync();

		var result = await db.WriteAsync(tx => ProviderStore.SaveAsync(tx, Hetzner with { Id = 99 }, TestDb.Ct));

		result.AssertFailure().AssertKind(FailureKind.NotFound);
	}

	private static async Task<Provider> SaveAsync(TestDb db, Provider provider) =>
		(await db.WriteAsync(tx => ProviderStore.SaveAsync(tx, provider, TestDb.Ct))).AssertOk();

	// records compare an ImmutableArray by reference, so compare the lists by their items
	private static void AssertSame(Provider expected, Provider actual)
	{
		Assert.Equal(
			(expected.Id, expected.Name, expected.Kind, expected.SupportsTsig),
			(actual.Id, actual.Name, actual.Kind, actual.SupportsTsig));
		Assert.Equal(expected.NsNames, actual.NsNames);
		Assert.Equal(expected.NsAddresses, actual.NsAddresses);
		Assert.Equal(expected.TransferIps, actual.TransferIps);
		Assert.Equal(expected.NotifyIps, actual.NotifyIps);
	}
}

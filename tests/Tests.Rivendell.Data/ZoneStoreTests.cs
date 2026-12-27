// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Globalization;
using Rivendell.Domain;
using Wrap.Linq;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Data.Tests;

public class ZoneStoreTests
{
	private static readonly DateTimeOffset Now =
		new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

	[Fact]
	public async Task Every_Type_Of_Record_Round_Trips()
	{
		using var db = await TestDb.CreateAsync();
		var zone = With(
			Rec(-1, "@", "A", "192.0.2.1", ttl: 300) with { Ddns = "home", Comment = "Set by \"DDNS\" — don't edit" },
			Rec(-2, "@", "AAAA", "2001:db8::1"),
			Rec(-3, "www", "CNAME", "example.com."),
			Rec(-4, "@", "MX", "10 mail.example.com."),
			Rec(-5, "nomail", "MX", "0 ."),
			Rec(-6, "@", "TXT", "\"v=spf1 -all\""),
			Rec(-7, "unicode", "TXT", "x") with { Data = new Txt("héllo 🌍 \"quoted\" \\ " + new string('x', 600)) },
			Rec(-8, "_sip._tcp", "SRV", "10 20 5060 sip.example.com."),
			Rec(-9, "@", "CAA", "0 issue \"letsencrypt.org\""),
			Rec(-10, "sub", "NS", "ns1.example.net."),
			Rec(-11, "*.dev", "A", "192.0.2.2"),
			Rec(-12, "_443._tcp", "TLSA", "3 1 1 AABB"));

		var saved = await db.AddAsync(zone);
		var loaded = await db.LoadAsync(saved.Id);

		Assert.Equal(saved.Records, loaded.Records);
		Assert.All(saved.Records, x => Assert.True(x.Id > 0));
		Assert.Equal(zone.Records, loaded.Records.Select((x, i) => x with { Id = -1 - i }));
	}

	[Fact]
	public async Task The_Zone_Itself_Round_Trips()
	{
		using var db = await TestDb.CreateAsync();
		var zone = With() with
		{
			Serial = uint.MaxValue, // more than fits in an int
			DefaultTtl = 300,
			Soa = new(Name("dns.example.net"), 1, 2, 3, 4),
		};

		var saved = await db.AddAsync(zone);
		var loaded = await db.LoadAsync(saved.Id);

		Assert.True(saved.Id > 0);
		Assert.Equal(
			zone with { Id = saved.Id, Providers = [], Records = [] },
			loaded with { Providers = [], Records = [] });
	}

	[Fact]
	public async Task Every_Dnssec_State_Round_Trips()
	{
		using var db = await TestDb.CreateAsync();
		var saved = await db.AddAsync(With());

		foreach (var state in Enum.GetValues<DnssecState>())
		{
			await db.SaveAsync(saved with { Dnssec = state });

			Assert.Equal(state, (await db.LoadAsync(saved.Id)).Dnssec);
		}
	}

	// the first provider's first nameserver is the MNAME in the SOA, so the order matters
	[Fact]
	public async Task Providers_Keep_The_Order_They_Have_In_The_Zone()
	{
		using var db = await TestDb.CreateAsync();
		var saved = await db.AddAsync(With() with { Providers = [Use(Hetzner), Use(FreeDns)] });
		Assert.Equal(["Hetzner", "1984"], (await db.LoadAsync(saved.Id)).Providers.Select(x => x.Provider.Name));

		await db.SaveAsync(saved with { Providers = [Use(FreeDns), Use(Hetzner)] });

		Assert.Equal(["1984", "Hetzner"], (await db.LoadAsync(saved.Id)).Providers.Select(x => x.Provider.Name));
	}

	[Fact]
	public async Task The_Nameservers_That_A_Zone_Leaves_Out_Round_Trip()
	{
		using var db = await TestDb.CreateAsync();
		var omitted = Hetzner.NsNames[..1];

		var saved = await db.AddAsync(
			With() with { Providers = [Use(Hetzner) with { Omitted = omitted }, Use(FreeDns)] });
		var loaded = await db.LoadAsync(saved.Id);

		Assert.Equal(omitted, loaded.Providers[0].Omitted);
		Assert.Empty(loaded.Providers[1].Omitted);
	}

	[Fact]
	public async Task Each_Zone_Has_Its_Own_Key_At_The_Same_Provider()
	{
		// Arrange
		using var db = await TestDb.CreateAsync();
		var com = await db.AddAsync(With() with { Providers = [Use(Hetzner, "com-key", "YQ==")] });
		var org = await db.AddAsync(With() with { Name = Name("example.org"), Providers = [Use(Hetzner, "org-key", "Yg==")] });

		// Act
		TsigKey[] keys = [(await db.LoadAsync(com.Id)).Providers[0].Key, (await db.LoadAsync(org.Id)).Providers[0].Key];

		// Assert
		Assert.Equal([new("com-key", "YQ=="), new("org-key", "Yg==")], keys);
	}

	[Fact]
	public async Task A_Secret_Is_Added_Only_Where_Its_Key_Has_None()
	{
		// Arrange: two zones used one key before each had its own
		using var db = await TestDb.CreateAsync();
		var missing = new TsigKey("Old.Key", M.None);
		var com = await db.AddAsync(With() with { Providers = [new(Hetzner, missing)] });
		var org = await db.AddAsync(With() with { Name = Name("example.org"), Providers = [new(Hetzner, missing)] });
		var net = await db.AddAsync(With() with { Name = Name("example.net"), Providers = [Use(Hetzner, "old.key", "bmV3")] });

		// Act: BIND ignores case in a key's name
		var added = await db.WriteAsync(tx => ZoneStore.AddSecretAsync(tx, "old.key", "b2xk", TestDb.Ct));
		var other = await db.WriteAsync(tx => ZoneStore.AddSecretAsync(tx, "other.key", "b3RoZXI=", TestDb.Ct));

		// Assert
		Assert.Equal((2, 0), (added.AssertOk(), other.AssertOk()));
		foreach (var (zone, key) in new[] { (com, "Old.Key b2xk"), (org, "Old.Key b2xk"), (net, "old.key bmV3") })
		{
			var saved = (await db.LoadAsync(zone.Id)).Providers[0].Key;
			Assert.Equal(key, $"{saved.Name} {saved.Secret.AssertSome()}");
		}
	}

	[Fact]
	public async Task Saving_Again_Changes_Adds_And_Removes_Records_And_Keeps_Their_Ids()
	{
		using var db = await TestDb.CreateAsync();
		var first = await db.AddAsync(With(
			Rec(-1, "a", "A", "192.0.2.1"),
			Rec(-2, "b", "A", "192.0.2.2"),
			Rec(-3, "c", "A", "192.0.2.3")));

		var changed = first.Records[2] with { Ttl = 60 };
		var added = Rec(-1, "d", "A", "192.0.2.4");
		var second = await db.SaveAsync(first with { Records = [added, changed, first.Records[0]] });

		var loaded = await db.LoadAsync(first.Id);
		Assert.Equal([first.Records[0], changed, second.Records[0]], loaded.Records);
		Assert.Equal(second.Records.OrderBy(x => x.Id), loaded.Records);
	}

	// updating them one at a time would break the unique constraint half way
	[Fact]
	public async Task Two_Records_Can_Swap_Their_Data()
	{
		using var db = await TestDb.CreateAsync();
		var saved = await db.AddAsync(With(
			Rec(-1, "www", "A", "192.0.2.1") with { Comment = "main" },
			Rec(-2, "www", "A", "192.0.2.2") with { Comment = "backup" }));
		var (one, two) = (saved.Records[0], saved.Records[1]);

		await db.SaveAsync(saved with { Records = [one with { Data = two.Data }, two with { Data = one.Data }] });

		Assert.Equal(
			[one with { Data = two.Data }, two with { Data = one.Data }],
			(await db.LoadAsync(saved.Id)).Records);
	}

	// otherwise an old browser tab could edit or delete the wrong record (#10)
	[Fact]
	public async Task The_Id_Of_A_Deleted_Record_Is_Never_Used_Again()
	{
		using var db = await TestDb.CreateAsync();
		var first = await db.AddAsync(With(Rec(-1, "a", "A", "192.0.2.1")));

		var second = await db.SaveAsync(first with { Records = [Rec(-1, "b", "A", "192.0.2.2")] });

		Assert.NotEqual(first.Records[0].Id, second.Records[0].Id);
	}

	// one tab deletes the record, then another that still shows it saves the zone
	[Fact]
	public async Task A_Deleted_Record_Cannot_Be_Saved_Again_Under_Its_Old_Id()
	{
		using var db = await TestDb.CreateAsync();
		var stale = await db.AddAsync(With(Rec(-1, "a", "A", "192.0.2.1"), Rec(-2, "b", "A", "192.0.2.2")));
		var current = await db.SaveAsync(stale with { Records = [stale.Records[1]] });

		var result = await db.WriteAsync(tx => ZoneStore.SaveAsync(tx, stale, Now, TestDb.Ct));

		result.AssertFailure().AssertKind(FailureKind.Conflict);
		Assert.Equal(current.Records, (await db.LoadAsync(stale.Id)).Records);
	}

	// SaveAsync replaces every record, so this relies on loading and saving in one write transaction
	[Fact]
	public async Task Changes_Made_At_The_Same_Time_Are_All_Kept()
	{
		using var db = await TestDb.CreateAsync();
		var zone = await db.AddAsync(With());

		string[] names = ["a", "b", "c", "d", "e", "f", "g", "h"];
		var results = await Task.WhenAll(names.Select(name => Task.Run(
			() => db.WriteAsync(tx =>
				from current in ZoneStore.LoadAsync(tx, zone.Id, TestDb.Ct)
				let records = current.Records.Add(Rec(-1, name, "A", "192.0.2.1"))
				from saved in ZoneStore.SaveAsync(tx, current with { Records = records }, Now, TestDb.Ct)
				select saved),
			TestDb.Ct)));

		Assert.All(results, x => x.AssertOk());
		Assert.Equal(names, (await db.LoadAsync(zone.Id)).Records.Select(x => x.Name.Value).Order());
	}

	[Fact]
	public async Task The_Id_Of_A_Deleted_Zone_Is_Never_Used_Again()
	{
		using var db = await TestDb.CreateAsync();
		var first = await db.AddAsync(With());
		(await db.WriteAsync(tx => ZoneStore.DeleteAsync(tx, first.Id, TestDb.Ct))).AssertOk();

		var second = await db.AddAsync(With());

		Assert.NotEqual(first.Id, second.Id);
	}

	[Fact]
	public async Task A_Failed_Save_Changes_Nothing()
	{
		using var db = await TestDb.CreateAsync();
		var saved = await db.AddAsync(With(Rec(-1, "a", "A", "192.0.2.1")));
		var duplicates = saved with
		{
			Serial = saved.Serial + 1,
			Records = [Rec(-1, "b", "A", "192.0.2.2"), Rec(-2, "b", "A", "192.0.2.2")],
		};

		var result = await db.WriteAsync(tx => ZoneStore.SaveAsync(tx, duplicates, Now, TestDb.Ct));

		result.AssertFailure().AssertKind(FailureKind.Conflict);

		var loaded = await db.LoadAsync(saved.Id);
		Assert.Equal(saved.Serial, loaded.Serial);
		Assert.Equal(saved.Records, loaded.Records);
	}

	[Fact]
	public async Task A_Zone_Cannot_Take_Another_Zones_Record_Or_Name()
	{
		using var db = await TestDb.CreateAsync();
		var one = await db.AddAsync(With(Rec(-1, "a", "A", "192.0.2.1")));
		var two = await db.AddAsync(With() with { Name = Name("another.example") });

		var takesRecord = two with { Records = one.Records };
		var takesName = two with { Name = one.Name };

		var record = await db.WriteAsync(tx => ZoneStore.SaveAsync(tx, takesRecord, Now, TestDb.Ct));
		var name = await db.WriteAsync(tx => ZoneStore.SaveAsync(tx, takesName, Now, TestDb.Ct));

		record.AssertFailure().AssertKind(FailureKind.Conflict);
		name.AssertFailure().AssertKind(FailureKind.Conflict);
		Assert.Equal(one.Records, (await db.LoadAsync(one.Id)).Records);
	}

	[Fact]
	public async Task A_Zone_That_Does_Not_Exist_Is_Not_Found()
	{
		using var db = await TestDb.CreateAsync();
		var zone = With() with { Id = 99, Providers = [] };

		var load = await db.ReadAsync(tx => ZoneStore.LoadAsync(tx, 99, TestDb.Ct));
		var save = await db.WriteAsync(tx => ZoneStore.SaveAsync(tx, zone, Now, TestDb.Ct));
		var delete = await db.WriteAsync(tx => ZoneStore.DeleteAsync(tx, 99, TestDb.Ct));

		load.AssertFailure().AssertKind(FailureKind.NotFound);
		save.AssertFailure().AssertKind(FailureKind.NotFound);
		delete.AssertFailure().AssertKind(FailureKind.NotFound);
	}

	[Fact]
	public async Task Deleting_A_Zone_Deletes_What_Belongs_To_It_And_Nothing_Else()
	{
		using var db = await TestDb.CreateAsync();
		var gone = await db.AddAsync(With(Rec(-1, "a", "A", "192.0.2.1")));
		var kept = await db.AddAsync(With(Rec(-1, "a", "A", "192.0.2.1")) with { Name = Name("another.example") });
		(await db.WriteAsync(tx => SnapshotStore.AddAsync(tx, gone, "text", "edit", Now, TestDb.Ct))).AssertOk();

		(await db.WriteAsync(tx => ZoneStore.DeleteAsync(tx, gone.Id, TestDb.Ct))).AssertOk();

		Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM snapshot"));
		Assert.Equal(1, await db.ScalarAsync("SELECT count(*) FROM record"));
		Assert.Equal(2, await db.ScalarAsync("SELECT count(*) FROM zone_provider"));
		Assert.Equal(2, await db.ScalarAsync("SELECT count(*) FROM provider"));
		Assert.Equal(kept.Records, (await db.LoadAsync(kept.Id)).Records);
	}

	[Fact]
	public async Task AllAsync_Returns_Every_Zone_In_Order_Of_Name()
	{
		using var db = await TestDb.CreateAsync();
		await db.AddAsync(With(Rec(-1, "a", "A", "192.0.2.1")));
		await db.AddAsync(With() with { Name = Name("another.example") });

		var zones = (await db.ReadAsync(tx => ZoneStore.AllAsync(tx, TestDb.Ct))).AssertOk();

		Assert.Equal(["another.example.", "example.com."], zones.Select(x => x.Name.Value));
		Assert.Equal([0, 1], zones.Select(x => x.Records.Length));
		Assert.All(zones, x => Assert.Equal(2, x.Providers.Length));
	}

	[Theory]
	[InlineData("UPDATE zone SET name = 'not a name'")]
	[InlineData("UPDATE zone SET soa_rname = 'not a name'")]
	[InlineData("UPDATE zone SET dnssec = 'Off'")]
	[InlineData("UPDATE zone SET serial = -1")]
	[InlineData("UPDATE zone SET serial = 4294967296")]
	[InlineData("UPDATE record SET name = 'not a name'")]
	[InlineData("UPDATE record SET ttl = -1")]
	[InlineData("UPDATE record SET rdata = '999.0.2.1'")]
	[InlineData("UPDATE record SET type = 'SOA'")]
	[InlineData("UPDATE provider SET ns_names = 'not json'")]
	[InlineData("UPDATE provider SET ns_names = 'null'")]
	[InlineData("UPDATE provider SET ns_names = '[null]'")]
	[InlineData("UPDATE provider SET notify_ips = '[\"localhost\"]'")]
	public async Task A_Row_That_Is_Not_Valid_Is_A_Failure(string sql)
	{
		using var db = await TestDb.CreateAsync();
		var saved = await db.AddAsync(With(Rec(-1, "a", "A", "192.0.2.1")));
		await db.ExecuteAsync(sql);

		(await db.ReadAsync(tx => ZoneStore.LoadAsync(tx, saved.Id, TestDb.Ct))).AssertFailure();
		(await db.ReadAsync(tx => ZoneStore.AllAsync(tx, TestDb.Ct))).AssertFailure();
	}

	[Fact]
	public async Task Saving_Again_Keeps_The_Time_The_Zone_Was_Created()
	{
		using var db = await TestDb.CreateAsync();
		var saved = await db.AddAsync(With(), Now);

		await db.SaveAsync(saved, Now.AddHours(1).ToOffset(TimeSpan.FromHours(5)));

		Assert.Equal(1, await db.ScalarAsync(string.Create(CultureInfo.InvariantCulture, $"""
			SELECT count(*) FROM zone
			WHERE created_at = '{Now:O}' AND updated_at = '{Now.AddHours(1):O}'
			""")));
	}
}

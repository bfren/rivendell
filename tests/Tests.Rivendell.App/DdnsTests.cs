// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Data;
using Rivendell.Domain;
using static Rivendell.App.Tests.PublishFixture;
using static Rivendell.Domain.Tests.Zones;
using Record = Rivendell.Domain.Record;

namespace Rivendell.App.Tests;

/// <summary>
/// Keeping DDNS records up to date, with a real database and a pretend relay.
/// </summary>
public class DdnsTests
{
	private const string Old =
		"8.8.8.8";

	private const string New =
		"8.8.4.4";

	[Fact]
	public async Task A_New_Address_Counts_Once_It_Has_Been_Seen_Twice()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var zone = await AddAsync(fixture);

		// Act
		await CheckAsync(fixture, Old);
		var once = await AddressesAsync(fixture, zone);
		await CheckAsync(fixture, Old);
		var twice = await AddressesAsync(fixture, zone);
		await CheckAsync(fixture, New);
		var changed = await AddressesAsync(fixture, zone);
		await CheckAsync(fixture, New);

		// Assert
		Assert.Equal(["192.0.2.1", "192.0.2.2", "2001:db8::1"], once);
		Assert.Equal([Old, "192.0.2.2", "2001:db8::1"], twice);
		Assert.Equal(twice, changed);
		Assert.Equal([New, "192.0.2.2", "2001:db8::1"], await AddressesAsync(fixture, zone));
		Assert.Equal(["ddns", "ddns", "import"], (await fixture.HistoryAsync(zone.Id)).Select(x => x.Reason));
	}

	[Fact]
	public async Task An_Address_Seen_Only_Once_Is_Ignored()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var zone = await AddAsync(fixture);

		// Act
		foreach (var address in (string[])[Old, Old, New, Old, Old])
		{
			await CheckAsync(fixture, address);
		}

		// Assert
		Assert.Equal(Old, (await AddressesAsync(fixture, zone))[0]);
		Assert.Equal(2, (await fixture.HistoryAsync(zone.Id)).Count()); // the import, and one update
	}

	// restoring brings back the address of that time, although home's has not changed (#18)
	[Fact]
	public async Task A_Restored_Record_Is_Put_Right()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var zone = await AddAsync(fixture);
		var imported = (await fixture.HistoryAsync(zone.Id)).Single();
		await CheckAsync(fixture, New);
		await CheckAsync(fixture, New);
		(await HistoryPages.RestoreAsync(zone.Id, imported.Id, fixture.Editor, Ct)).AssertOk();
		var restored = await AddressesAsync(fixture, zone);

		// Act
		await CheckAsync(fixture, New);

		// Assert
		Assert.Equal("192.0.2.1", restored[0]);
		Assert.Equal(New, (await AddressesAsync(fixture, zone))[0]);
	}

	[Theory]
	[InlineData("key=\t10.0.0.1:51820\n")] // not public
	[InlineData("key=\t(none)\n")]
	[InlineData(null)] // no answer
	public async Task A_Failed_Lookup_Changes_Nothing(string? endpoints)
	{
		// Arrange
		using var fixture = await CreateAsync();
		var zone = await AddAsync(fixture);
		await CheckAsync(fixture, Old);
		var deps = Deps(fixture, "") with
		{
			Endpoints = _ => (endpoints is null ? R.Fail("no answer") : R.Wrap(endpoints)).AsTask(),
		};

		// Act
		var first = await Ddns.CheckAsync(deps, Ct);
		var second = await Ddns.CheckAsync(deps, Ct);
		var during = await AddressesAsync(fixture, zone);
		await CheckAsync(fixture, Old); // the address seen before them still counts

		// Assert
		first.AssertFailure();
		second.AssertFailure();
		Assert.Equal("192.0.2.1", during[0]);
		Assert.Equal(Old, (await AddressesAsync(fixture, zone))[0]);
	}

	[Fact]
	public async Task A_Zone_That_Can_Not_Be_Published_Does_Not_Stop_The_Others()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var broken = await AddAsync(fixture, "example.com");
		var zone = await AddAsync(fixture, "example.org");
		await CheckAsync(fixture, New);
		var deps = Deps(fixture, New) with
		{
			Publish = request => request is EditZone edit && edit.ZoneId == broken.Id
				? R.Fail("it is broken").AsTask<Published>()
				: fixture.PublishAsync(request),
		};

		// Act
		var failures = (await Ddns.CheckAsync(deps, Ct)).AssertOk();

		// Assert
		Assert.Equal("it is broken", Assert.Single(failures).ToString());
		Assert.Equal("192.0.2.1", (await AddressesAsync(fixture, broken))[0]);
		Assert.Equal(New, (await AddressesAsync(fixture, zone))[0]);
	}

	[Fact]
	public async Task The_Checks_Go_On_After_A_Failure_Or_An_Exception()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var asked = 0;
		var log = new List<string>();
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
		var deps = Deps(fixture, New) with
		{
			Endpoints = async _ =>
			{
				switch (++asked)
				{
					case 1:
						return R.Fail("it is broken");
					case 2:
						throw new InvalidOperationException("it is very broken");
					default:
						await stop.CancelAsync();
						return R.Fail("it was stopped"); // not worth logging
				}
			},
		};

		// Act
		await Ddns.RunAsync(deps, TimeSpan.FromMilliseconds(1), f => log.Add(f.ToString()), stop.Token)
			.WaitAsync(TimeSpan.FromSeconds(30), Ct);

		// Assert
		Assert.Equal(3, asked);
		Assert.Equal(2, log.Count);
		Assert.Equal("it is broken", log[0]);
	}

	private static DdnsDeps Deps(PublishFixture fixture, string address) =>
		new(
			Endpoints: _ => R.Wrap($"key=\t{address}:51820\n").AsTask(),
			ReplaceLast: (seen, ct) => fixture.WriteAsync(tx => HomeIpStore.ReplaceAsync(tx, seen, Now, ct)),
			Zones: fixture.Deps.Zones,
			Publish: fixture.PublishAsync);

	private static async Task CheckAsync(PublishFixture fixture, string address) =>
		Assert.Empty((await Ddns.CheckAsync(Deps(fixture, address), Ct)).AssertOk());

	// a record that follows home's address, one that doesn't, and an IPv6 one that is marked but is left alone
	private static async Task<Zone> AddAsync(PublishFixture fixture, string name = "example.com")
	{
		var add = await fixture.NewZoneAsync(name);
		ImmutableArray<Record> records =
			[
				Rec(-1, "www", "A", "192.0.2.1") with { Ddns = HomeIp.Source },
				Rec(-2, "fixed", "A", "192.0.2.2"),
				Rec(-3, "www", "AAAA", "2001:db8::1") with { Ddns = HomeIp.Source },
			];
		var zone = add.Zone with { Records = records };
		return (await fixture.PublishAsync(add with { Zone = zone })).AssertOk().Zones[0];
	}

	private static async Task<List<string>> AddressesAsync(PublishFixture fixture, Zone zone) =>
		[.. (await fixture.LoadAsync(zone.Id)).Records.Select(x => RDataText.Render(x.Data))];
}

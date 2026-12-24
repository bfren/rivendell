// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using Rivendell.Domain;
using Wrap.Extensions;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Bind.Tests;

/// <summary>
/// The rendered files against the real <c>named-checkzone</c>, <c>named-checkconf</c>, <c>rndc</c> and <c>named</c>.
/// </summary>
public class RealBindTests(BindContainer bind) : IClassFixture<BindContainer>
{
	private static CancellationToken Ct =>
		TestContext.Current.CancellationToken;

	[Fact]
	public async Task Bind_Says_Which_Version_It_Is_And_When_It_Started()
	{
		// Act
		var status = (await Rndc.StatusAsync(bind.RunAsync, Ct)).AssertOk();

		// Assert
		Assert.StartsWith("9.", status.Version);
		Assert.InRange(status.Started, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
	}

	// BIND is running, and only refuses the app, so this must not look like BIND being down
	[Fact]
	public async Task A_Wrong_Key_Does_Not_Mean_That_Bind_Is_Down()
	{
		// Arrange
		Task<Result<ProcessOutput>> WithWrongKeyAsync(string tool, IReadOnlyList<string> args, CancellationToken ct) =>
			bind.RunAsync(
				"sh", ["-c", $"rndc-confgen -a -c /tmp/wrong.key && {tool} -k /tmp/wrong.key {string.Join(' ', args)}"], ct);

		// Act
		var failure = (await Rndc.StatusAsync(WithWrongKeyAsync, Ct)).AssertFailure();

		// Assert
		Assert.Contains("rndc failed", failure.ToString());
		Assert.NotEqual(FailureKind.Unavailable, failure.Kind);
	}

	[Fact]
	public async Task A_Zone_With_Every_Record_Type_Passes()
	{
		// Arrange
		var zone = With(
			Rec(1, "@", "A", "192.0.2.1"),
			Rec(2, "*.dev", "AAAA", "2001:db8::1"),
			Rec(3, "www", "CNAME", "example.com."),
			Rec(4, "@", "MX", "10 mail.example.org."),
			Rec(5, "@", "TXT", "\"v=spf1 \\\"quoted\\\" \\\\ -all\""),
			Rec(6, "long", "TXT", $"\"{new string('a', 255)}\" \"{new string('b', 255)}\""),
			Rec(7, "_sip._tcp", "SRV", "10 5 5060 sip.example.org."),
			Rec(8, "@", "CAA", "0 issue \"letsencrypt.org\""),
			Rec(9, "sub", "NS", "ns1.example.org."),
			Rec(10, "_443._tcp", "TLSA", "3 1 1 " + new string('A', 64)))
			with
		{ Name = Name("types.example") };

		// Act
		var result = await PutZoneAsync(zone);

		// Assert
		result.AssertOk();
	}

	// if the checks looked names up, this would wait for the network and print a warning about the name
	[Fact]
	public async Task The_Check_Does_Not_Look_Up_Names_Outside_The_Zone()
	{
		// Arrange
		var zone = With(Rec(1, "@", "MX", "10 mail.invalid.")) with { Name = Name("lookup.example") };
		var output = "";

		// Act
		var result = await ZoneFiles.PutZoneAsync(
			bind.Paths,
			async (tool, args, ct) =>
			{
				var ran = await bind.RunAsync(tool, args, ct);
				output = ran.AssertOk().StdOut;
				return ran;
			},
			zone.Name,
			ZoneFile.Render(zone),
			Ct);

		// Assert
		result.AssertOk();
		Assert.Contains("OK", output);
		Assert.DoesNotContain("mail.invalid", output);
	}

	// named refuses to load a zone with a host name like this, but without '-k fail' the check only warns
	[Fact]
	public async Task A_Bad_Host_Name_Is_Refused_And_The_Old_File_Kept()
	{
		// Arrange
		var zone = With() with { Name = Name("refused.example") };
		(await PutZoneAsync(zone)).AssertOk();
		var good = ZoneFile.Render(zone);

		// Act
		var result = await ZoneFiles.PutZoneAsync(
			bind.Paths,
			bind.RunAsync,
			zone.Name,
			good + "a_b 3600 IN A 192.0.2.1\n",
			Ct);

		// Assert
		Assert.Contains("bad owner name", result.AssertFailure().ToString());
		Assert.Equal(good, await File.ReadAllTextAsync(bind.Paths.ZonePath(zone.Name), Ct));
	}

	// named-checkzone reads the name as its options, and -h makes it pass without reading the file, which is why
	// ZoneRules refuses such a name (#156)
	[Fact]
	public async Task The_Check_Passes_Anything_For_A_Zone_Name_That_Starts_With_A_Hyphen_And_H()
	{
		// Act
		var check = await ZoneFiles.CheckZoneAsync(
			bind.Paths, bind.RunAsync, Name("-hyphen.example"), "not a zone file", Ct);

		// Assert
		Assert.True(check.AssertOk().Passed);
	}

	// the zones don't exist as files, as named-checkconf only reads the configuration
	[Fact]
	public async Task A_Configuration_With_Every_Policy_Passes()
	{
		// Arrange
		var zones = Enum.GetValues<DnssecState>()
			.Select(x => With() with { Name = Name($"{x}.example"), Dnssec = x });
		var paths = new BindPaths(bind.Paths.Directory + "/policies");

		// Act
		var result = await ZoneFiles.PutConfAsync(paths, bind.RunAsync, [.. zones], Ct);

		// Assert
		result.AssertOk();
	}

	[Fact]
	public async Task A_Configuration_That_Is_Not_Valid_Is_Refused()
	{
		// Arrange
		var zone = With() with { Providers = [Use(FreeDns, "not\"valid")] };
		var paths = new BindPaths(bind.Paths.Directory + "/refused");

		// Act
		var result = await ZoneFiles.PutConfAsync(paths, bind.RunAsync, [zone], Ct);

		// Assert
		result.AssertFailure().AssertKind(FailureKind.Invalid);
		Assert.False(File.Exists(paths.ConfPath));
	}

	// BIND would refuse it when it reads it, and then every later change too (#69)
	[Fact]
	public async Task Two_Keys_With_One_Name_Are_Refused()
	{
		// Arrange
		var other = With() with { Name = Name("other.example"), Providers = [Use(Hetzner, "HETZNER-xfr", "b3RoZXI=")] };
		var paths = new BindPaths(bind.Paths.Directory + "/duplicate");

		// Act
		var result = await ZoneFiles.PutConfAsync(paths, bind.RunAsync, [With(), other], Ct);

		// Assert
		Assert.Contains("already exists", result.AssertFailure().ToString());
	}

	[Fact]
	public async Task Reconfig_Is_Enough_For_A_New_Key_To_Copy_Only_Its_Own_Zone()
	{
		// Arrange
		Zone[] zones =
		[
			With() with { Name = Name("one.example"), Providers = [Use(FreeDns, "one-key", "b25lb25lb25l")] },
			With() with { Name = Name("two.example"), Providers = [Use(FreeDns, "two-key", "dHdvdHdvdHdv")] },
		];
		foreach (var zone in zones)
		{
			(await PutZoneAsync(zone)).AssertOk();
		}

		// Act
		(await ZoneFiles.PutConfAsync(bind.Paths, bind.RunAsync, [.. zones], Ct)).AssertOk();
		(await Rndc.ReconfigAsync(bind.RunAsync, Ct)).AssertOk();
		for (var i = 0; i < 20 && !await CopiedAsync("one", "one-key:b25lb25lb25l"); i++)
		{
			await Task.Delay(100, Ct); // BIND may need a moment
		}

		// Assert
		Assert.True(await CopiedAsync("one", "one-key:b25lb25lb25l"));
		Assert.True(await CopiedAsync("two", "two-key:dHdvdHdvdHdv"));
		Assert.False(await CopiedAsync("two", "one-key:b25lb25lb25l"));

		async Task<bool> CopiedAsync(string zone, string key) =>
			(await bind.RunAsync(
				"dig",
				["@127.0.0.1", "-p", "5353", "-y", "hmac-sha256:" + key, zone + ".example", "AXFR"],
				Ct)).AssertOk().StdOut.Contains("SOA", StringComparison.Ordinal);
	}

	// the address lets it into its own zones only, and never into one whose provider uses a key (#215)
	[Fact]
	public async Task A_Provider_Without_TSIG_Can_Copy_Its_Zone_From_Its_Own_Address_Only()
	{
		// Arrange
		var here = FreeDns with { SupportsTsig = false, TransferIps = [IPAddress.Loopback] };
		var elsewhere = here with { TransferIps = [IPAddress.Parse("192.0.2.1")] };
		Zone[] zones =
		[
			With() with { Name = Name("here.example"), Providers = [new(here, TsigKey.NotMade)] },
			With() with { Name = Name("elsewhere.example"), Providers = [new(elsewhere, TsigKey.NotMade)] },
			With() with { Name = Name("keyed.example"), Providers = [Use(here with { SupportsTsig = true }, "a-key")] },
		];
		foreach (var zone in zones)
		{
			(await PutZoneAsync(zone)).AssertOk();
		}

		// Act
		(await ZoneFiles.PutConfAsync(bind.Paths, bind.RunAsync, [.. zones], Ct)).AssertOk();
		(await Rndc.ReconfigAsync(bind.RunAsync, Ct)).AssertOk();
		foreach (var zone in zones)
		{
			// so that a refusal isn't only a zone that hasn't been loaded yet
			await WaitForAsync(zone.Name.Value, "ns0.1984.is.", "NS");
		}

		// Assert
		Assert.True(await CopiedAsync("here"));
		Assert.False(await CopiedAsync("elsewhere"));
		Assert.False(await CopiedAsync("keyed"));

		async Task<bool> CopiedAsync(string zone) =>
			(await bind.RunAsync("dig", ["@127.0.0.1", "-p", "5353", zone + ".example", "AXFR"], Ct))
				.AssertOk().StdOut.Contains("SOA", StringComparison.Ordinal);
	}

	[Fact]
	public async Task Bind_Serves_A_New_Zone_Then_Its_Changes_Until_It_Is_Removed()
	{
		// Arrange
		var zone = With(Rec(1, "www", "A", "192.0.2.1")) with { Name = Name("served.example") };
		var changed = zone with { Serial = zone.Serial + 1, Records = [Rec(1, "www", "A", "192.0.2.2")] };

		// Act and assert: add
		(await PutZoneAsync(zone)).AssertOk();
		(await ZoneFiles.PutConfAsync(bind.Paths, bind.RunAsync, [zone], Ct)).AssertOk();
		(await Rndc.ReloadAsync(bind.RunAsync, zone.Name, Ct)).AssertFailure(); // needs a reconfig first
		(await Rndc.NotifyAsync(bind.RunAsync, zone.Name, Ct)).AssertFailure();
		(await Rndc.ReconfigAsync(bind.RunAsync, Ct)).AssertOk();
		(await Rndc.ReloadAsync(bind.RunAsync, zone.Name, Ct)).AssertOk();
		(await Rndc.NotifyAsync(bind.RunAsync, zone.Name, Ct)).AssertOk();
		await AssertServesAsync("192.0.2.1");

		// change
		(await PutZoneAsync(changed)).AssertOk();
		(await Rndc.ReloadAsync(bind.RunAsync, zone.Name, Ct)).AssertOk();
		await AssertServesAsync("192.0.2.2");

		// remove
		(await ZoneFiles.PutConfAsync(bind.Paths, bind.RunAsync, [], Ct)).AssertOk();
		(await Rndc.ReconfigAsync(bind.RunAsync, Ct)).AssertOk();
		await AssertServesAsync("");
	}

	// signing raises the serial that BIND serves, so only the file's own shows that BIND refused a later one
	[Fact]
	public async Task The_Loaded_Serial_Stays_The_Same_When_Bind_Refuses_A_File_Even_If_It_Signs_The_Zone()
	{
		// Arrange
		var plain = With() with { Name = Name("plain.example") };
		var signed = With() with { Name = Name("signed.example"), Dnssec = DnssecState.Signing };
		(await PutZoneAsync(plain)).AssertOk();
		(await PutZoneAsync(signed)).AssertOk();
		(await LoadedAsync(plain)).AssertOk().AssertNone();
		(await ZoneFiles.PutConfAsync(bind.Paths, bind.RunAsync, [plain, signed], Ct)).AssertOk();
		(await Rndc.ReconfigAsync(bind.RunAsync, Ct)).AssertOk();
		await WaitForSerialAsync(plain);
		await WaitForSerialAsync(signed);

		// Act: past the check that would refuse them, as BIND could be stricter than it
		var good = signed with { Serial = signed.Serial + 1 };
		(await PutZoneAsync(good)).AssertOk();
		(await Rndc.ReloadAsync(bind.RunAsync, good.Name, Ct)).AssertOk();
		await WaitForSerialAsync(good);
		foreach (var zone in new[] { plain, good })
		{
			var bad = ZoneFile.Render(zone with { Serial = zone.Serial + 1 }) + "a_b 3600 IN A 192.0.2.1\n";
			await File.WriteAllTextAsync(bind.Paths.ZonePath(zone.Name), bad, Ct);
			(await Rndc.ReloadAsync(bind.RunAsync, zone.Name, Ct)).AssertOk();
		}

		await Task.Delay(500, Ct); // long enough for BIND to have read them

		// Assert
		Assert.Equal(plain.Serial, (await LoadedAsync(plain)).AssertOk().AssertSome());
		Assert.Equal(good.Serial, (await LoadedAsync(good)).AssertOk().AssertSome());

		Task<Result<Maybe<uint>>> LoadedAsync(Zone zone) =>
			Rndc.LoadedSerialAsync(bind.RunAsync, zone.Name, Ct);

		async Task WaitForSerialAsync(Zone zone)
		{
			for (var i = 0; i < 20 && !(await LoadedAsync(zone)).AssertOk().IsSomeAnd(x => x == zone.Serial); i++)
			{
				await Task.Delay(100, Ct);
			}

			Assert.Equal(zone.Serial, (await LoadedAsync(zone)).AssertOk().AssertSome());
		}
	}

	[Fact]
	public async Task A_Zone_From_FreeDns_Can_Be_Imported_And_Published()
	{
		// Arrange
		var zone = With() with { Name = Name("imported.example") };
		var text = FreeDnsAxfr.Replace("example.com", "imported.example", StringComparison.Ordinal);

		// Act
		var compiled = (await CompileAsync(zone.Name, text)).AssertOk();
		var imported = ZoneImport.Parse(zone.Name, compiled.Text).AssertOk();
		var result = await PutZoneAsync(zone with { Records = imported.Records });

		// Assert
		Assert.True(compiled.Passed);
		Assert.Empty(compiled.Messages);
		Assert.Empty(imported.Found.Errors);
		Assert.Equal(14, imported.Records.Length);
		result.AssertOk();
	}

	// a name that starts with a hyphen would be read as options without '--', and -k ignore lets the odd host name by
	[Fact]
	public async Task A_Hand_Written_Zone_File_Is_Read_With_What_Bind_Said_About_It()
	{
		// Arrange
		var name = Name("-ox.example");

		// Act
		var compiled = (await CompileAsync(
			name,
			"""
			$TTL 1h
			@ SOA ns hostmaster ( 5 1h 10m 4w 5m )
			  NS ns.example.net.
			a_b 300 A 192.0.2.1
			    600 A 192.0.2.2
			www.other.example. A 192.0.2.3
			_443._tcp TLSA 3 1 1 0C72AC70B745AC19998811B131D662C9AC69DBDBE7CB23E5B514B56664C5D3D6
			""")).AssertOk();
		var imported = ZoneImport.Parse(name, compiled.Text).AssertOk();

		// Assert
		Assert.Equal(
			["line 5: TTL set to prior TTL (300)", "line 6: ignoring out-of-zone data (www.other.example)"],
			compiled.Messages);
		Assert.Equal(5u, imported.Serial);
		Assert.Equal(
			["_443._tcp", "a_b", "a_b"],
			imported.Records.Select(x => x.Name.Value).Order(StringComparer.Ordinal));
	}

	[Fact]
	public async Task A_Line_That_Bind_Can_Not_Read_Is_Named()
	{
		// Act
		var compiled = (await CompileAsync(ExampleCom, FreeDnsAxfr + "\nbad 900 IN A 999.1.1.1\n")).AssertOk();

		// Assert
		Assert.False(compiled.Passed);
		Assert.Contains("line 22: near '999.1.1.1'", compiled.Messages[0]);
	}

	// the same answers that a provider and the parent's servers give
	[Fact]
	public async Task Dig_Finds_What_A_Server_Serves_And_What_A_Parent_Lists()
	{
		// Arrange: 'own' is served beside its parent, so the server gives its own NS records and not the parent's
		var parent = With(
			Rec(1, "sub", "NS", "ns1.example.org."),
			Rec(2, "sub", "NS", "ns2.example.org."),
			Rec(3, "own", "NS", "ns1.example.org."),
			Rec(4, "www", "A", "192.0.2.1"))
			with
		{ Name = Name("parent.example") };
		var own = With() with { Name = Name("own.parent.example") };
		(await PutZoneAsync(parent)).AssertOk();
		(await PutZoneAsync(own)).AssertOk();
		(await ZoneFiles.PutConfAsync(bind.Paths, bind.RunAsync, [parent, own], Ct)).AssertOk();
		(await Rndc.ReconfigAsync(bind.RunAsync, Ct)).AssertOk();
		await WaitForAsync("www.parent.example", "192.0.2.1");
		var server = new IPEndPoint(IPAddress.Loopback, 5353);

		// Act
		var served = await Dig.SerialAsync(bind.RunAsync, server, parent.Name, Ct);
		var notServed = await Dig.SerialAsync(bind.RunAsync, server, Name("-x.example"), Ct); // not read as an option
		var noAnswer = await Dig.SerialAsync(bind.RunAsync, new(IPAddress.Loopback, 5354), parent.Name, Ct);
		var listed = await Dig.DelegationAsync(AskBindAsync, Name("sub.parent.example"), Ct);
		var notListed = await Dig.DelegationAsync(AskBindAsync, Name("nothing.parent.example"), Ct);
		var hidden = await Dig.DelegationAsync(AskBindAsync, own.Name, Ct);

		// Assert
		Assert.Equal(parent.Serial, served.AssertOk().AssertSome());
		notServed.AssertOk().AssertNone();
		noAnswer.AssertFailure();
		Assert.Equal(
			["ns1.example.org.", "ns2.example.org."],
			listed.AssertOk().Select(x => x.Value).Order(StringComparer.Ordinal));
		Assert.Empty(notListed.AssertOk());
		hidden.AssertFailure();
	}

	// every question goes to the BIND in the container, as if it were the resolver and the parent's servers
	private Task<Result<ProcessOutput>> AskBindAsync(string tool, IReadOnlyList<string> args, CancellationToken ct) =>
		bind.RunAsync(
			tool,
			[args[0], "@127.0.0.1", "-p", "5353", .. args.Skip(1).Where(x => !x.StartsWith('@'))],
			ct);

	private Task<Result<CompiledZone>> CompileAsync(DomainName zone, string text) =>
		ZoneFiles.CompileZoneAsync(bind.Paths, bind.RunAsync, zone, text, Ct);

	private Task<Result<Swap>> PutZoneAsync(Zone zone) =>
		ZoneFiles.PutZoneAsync(bind.Paths, bind.RunAsync, zone.Name, ZoneFile.Render(zone), Ct);

	private Task AssertServesAsync(string address) =>
		WaitForAsync("www.served.example", address);

	// rndc only queues the work, so BIND may need a moment
	private async Task WaitForAsync(string name, string address, string type = "A")
	{
		var served = "";
		foreach (var _ in Enumerable.Range(0, 20))
		{
			served = await bind.DigAsync(name, type);
			if (served == address)
			{
				return;
			}

			await Task.Delay(100, Ct);
		}

		Assert.Equal(address, served);
	}
}

// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Domain;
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
		var zone = With() with { Providers = [FreeDns with { TsigKey = "not\"valid" }] };
		var paths = new BindPaths(bind.Paths.Directory + "/refused");

		// Act
		var result = await ZoneFiles.PutConfAsync(paths, bind.RunAsync, [zone], Ct);

		// Assert
		result.AssertFailure().AssertKind(FailureKind.Invalid);
		Assert.False(File.Exists(paths.ConfPath));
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
		(await Rndc.ReconfigAsync(bind.RunAsync, Ct)).AssertOk();
		(await Rndc.ReloadAsync(bind.RunAsync, zone.Name, Ct)).AssertOk();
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

	private Task<Result<Swap>> PutZoneAsync(Zone zone) =>
		ZoneFiles.PutZoneAsync(bind.Paths, bind.RunAsync, zone.Name, ZoneFile.Render(zone), Ct);

	// rndc only queues the work, so BIND may need a moment
	private async Task AssertServesAsync(string address)
	{
		var served = "";
		foreach (var _ in Enumerable.Range(0, 20))
		{
			served = await bind.DigAsync("www.served.example", "A");
			if (served == address)
			{
				return;
			}

			await Task.Delay(100, Ct);
		}

		Assert.Equal(address, served);
	}
}

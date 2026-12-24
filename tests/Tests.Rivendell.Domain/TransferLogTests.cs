// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Domain.Tests;

/// <summary>
/// What BIND's log says about providers (#76). The lines are from BIND 9.20.30 in the bfren/bind 1.1 image, with
/// deploy's named.conf, and only the addresses and names have been changed.
/// </summary>
public class TransferLogTests
{
	private const string Client =
		"client @0x70abec22b000 213.239.242.238#34838";

	private const string OtherClient =
		"client @0x70abec22b000 93.95.224.6#34838";

	private const string Keyless =
		$"2026-12-23T08:46:55.769Z security: {Client} (example.com): zone transfer 'example.com/AXFR/IN' denied";

	private const string OtherKey =
		$"2026-12-23T08:46:55.821Z security: {Client}/key k2 (EXAMPLE.com): zone transfer 'EXAMPLE.com/AXFR/IN' denied";

	private const string BadKey =
		$"2026-12-23T08:46:55.785Z security: {Client}: request has invalid signature: TSIG strange: tsig verify failure (BADKEY)";

	private const string BadSecret =
		$"2026-12-23T08:46:55.801Z security: {Client}: request has invalid signature: TSIG hetzner-xfr: tsig verify failure (BADSIG)";

	private const string BadTime =
		$"2026-12-23T08:46:55.801Z security: {Client}: request has invalid signature: TSIG hetzner-xfr: tsig verify failure (BADTIME)";

	private const string Started =
		$"2026-12-23T08:46:55.889Z xfer-out: {Client}/key hetzner-xfr (example.com): transfer of 'example.com/IN': AXFR started: TSIG hetzner-xfr (serial 1)";

	private const string Copied =
		$"2026-12-23T08:46:55.893Z xfer-out: {Client}/key hetzner-xfr (example.com): transfer of 'example.com/IN': AXFR ended: 1 messages, 3 records, 240 bytes, 0.004 secs (60000 bytes/sec) (serial 1)";

	private const string CopiedByIxfr =
		$"2026-12-23T08:46:55.873Z xfer-out: {Client}/key hetzner-xfr (example.com): transfer of 'example.com/IN': AXFR-style IXFR ended: 1 messages, 3 records, 240 bytes, 0.001 secs (240000 bytes/sec) (serial 1)";

	private const string CopiedWithOldKey =
		$"2026-12-23T08:46:55.893Z xfer-out: {Client}/key old (example.com): transfer of 'example.com/IN': AXFR ended: 1 messages, 3 records, 240 bytes, 0.004 secs (60000 bytes/sec) (serial 1)";

	[Fact]
	public void Parse_Reads_Every_Part_Of_A_Line()
	{
		// Act
		var entries = TransferLog.Parse(string.Join('\n', OtherKey, BadKey, Copied));

		// Assert
		var from = IPAddress.Parse("213.239.242.238");
		var at = new DateTimeOffset(2026, 12, 23, 8, 46, 55, TimeSpan.Zero);
		Assert.Equal(
			[
				new(at.AddMilliseconds(821), from, "k2", ExampleCom, TransferOutcome.Denied),
				new(at.AddMilliseconds(785), from, "strange", M.None, TransferOutcome.UnknownKey),
				new(at.AddMilliseconds(893), from, "hetzner-xfr", ExampleCom, TransferOutcome.Copied),
			],
			entries);
	}

	[Theory]
	[InlineData("")]
	[InlineData("example")]
	[InlineData(Started)]
	[InlineData($"2026-12-23T08:46:55.873Z xfer-out: {Client}/key k1 (example.com): transfer of 'example.com/IN': IXFR version not in journal, falling back to AXFR (serial 0)")]
	[InlineData($"2026-12-23T08:46:55.853Z xfer-out: {Client}/key k1 (nozone.com): bad zone transfer request: 'nozone.com/IN': non-authoritative zone (NOTAUTH)")]
	[InlineData($"not-a-time security: {Client} (example.com): zone transfer 'example.com/AXFR/IN' denied")]
	[InlineData("2026-12-23T08:46:55.769Z security: client @0x7 nowhere#1 (example.com): zone transfer 'example.com/AXFR/IN' denied")]
	[InlineData($"2026-12-23T08:46:55.801Z security: {Client}: request has invalid signature: TSIG k1: tsig verify failure (BADTRUNC)")]
	[InlineData("{\"cut\": \"off")]
	public void Parse_Leaves_Out_Other_Lines(string line) =>
		Assert.Empty(TransferLog.Parse(line));

	[Theory]
	[InlineData(Keyless, TransferOutcome.Denied)]
	[InlineData(OtherKey, TransferOutcome.Denied)]
	[InlineData(BadKey, TransferOutcome.UnknownKey)]
	[InlineData(BadSecret, TransferOutcome.WrongSecret)]
	[InlineData(BadTime, TransferOutcome.WrongClock)]
	public void A_Refusal_Lasts_Until_The_Provider_Copies_The_Zone(string line, TransferOutcome expected)
	{
		// Act
		var before = Last([CopiedWithOldKey, line]);
		var copying = Last([line, Started]);
		var after = Last([line, Copied]);
		var afterIxfr = Last([line, CopiedByIxfr]);

		// Assert
		Assert.Equal(expected, before.AssertSome().Outcome);
		Assert.Equal(expected, copying.AssertSome().Outcome);
		after.AssertNone();
		afterIxfr.AssertNone();
	}

	[Fact]
	public void The_Last_Refusal_Wins() =>
		Assert.Equal(TransferOutcome.WrongSecret, Last([Keyless, BadKey, BadSecret]).AssertSome().Outcome);

	// the unknown key may be for another zone at the provider, and this zone's own problem must not be lost
	[Fact]
	public void An_Unknown_Key_Never_Hides_What_Is_Certain()
	{
		// Act
		var refused = Last([BadSecret, BadKey]);
		var copied = Last([Copied, BadKey]);

		// Assert
		Assert.Equal(TransferOutcome.WrongSecret, refused.AssertSome().Outcome);
		copied.AssertNone();
	}

	// each provider had one key for all its zones before #69, and those zones still have it
	[Theory]
	[InlineData(BadSecret)]
	[InlineData(BadTime)]
	public void A_Shared_Key_May_Be_About_Another_Zone(string line)
	{
		// Act
		var copied = Last([Copied, line], shared: true);
		var alone = Last([line], shared: true);

		// Assert
		copied.AssertNone();
		alone.AssertSome();
	}

	// it has nothing to copy until the zone changes, so the log would never say that a problem was put right
	[Theory]
	[InlineData(Keyless)]
	[InlineData(OtherKey)]
	[InlineData(BadKey)]
	[InlineData(BadSecret)]
	[InlineData(BadTime)]
	public void A_Provider_That_Is_Up_To_Date_Has_No_Refusal(string line) =>
		Last([line], current: true).AssertNone();

	[Fact]
	public void Another_Provider_Or_Zone_Is_Left_Out()
	{
		// Arrange
		string[] lines =
		[
			Keyless.Replace(Client, OtherClient, StringComparison.Ordinal),
			BadKey.Replace(Client, OtherClient, StringComparison.Ordinal),
			Keyless.Replace("example.com", "example.org", StringComparison.Ordinal),
			BadSecret.Replace("hetzner-xfr", "1984-xfr", StringComparison.Ordinal),
		];

		// Act
		var none = Last(lines);
		var copiedElsewhere = Last(
			[
				Keyless,
				Copied.Replace("example.com", "example.org", StringComparison.Ordinal),
				Copied.Replace(Client, OtherClient, StringComparison.Ordinal).Replace("hetzner", "1984", StringComparison.Ordinal),
			]);

		// Assert
		none.AssertNone();
		Assert.Equal(TransferOutcome.Denied, copiedElsewhere.AssertSome().Outcome);
	}

	// BIND hears of a new key a moment after it is made, and until then it refuses the right one
	[Fact]
	public void The_Right_Key_Was_Only_Refused_Before_BIND_Had_It()
	{
		// Act
		var result = Last(
			[
				BadKey.Replace("strange", "HETZNER-xfr", StringComparison.Ordinal),
				OtherKey.Replace("k2", "hetzner-xfr", StringComparison.Ordinal),
			]);

		// Assert
		result.AssertNone();
	}

	// with no key in the log, only the address tells one such provider from another (#215)
	[Theory]
	[InlineData("213.239.242.238", true)]
	[InlineData("192.0.2.9", false)]
	public void A_Copy_Without_A_Key_Counts_Only_From_A_Transfer_Address(string from, bool counts)
	{
		// Arrange
		var chosen = new ZoneProvider(Hetzner with { SupportsTsig = false }, TsigKey.NotMade);
		var copied = Copied
			.Replace("/key hetzner-xfr", "", StringComparison.Ordinal)
			.Replace("213.239.242.238", from, StringComparison.Ordinal);

		// Act
		var result = TransferLog.LastRefusal(
			TransferLog.Parse($"{BadKey}\n{copied}"), ExampleCom, chosen, shared: true, current: false);

		// Assert
		Assert.Equal(counts, result is None);
	}

	[Theory]
	[InlineData("213.239.242.238", false)] // BIND had not been told yet
	[InlineData("213.133.100.103", true)]
	public void Without_A_Key_A_Refusal_Means_The_Wrong_Address(string from, bool refused)
	{
		// Arrange
		var chosen = new ZoneProvider(Hetzner with { SupportsTsig = false }, TsigKey.NotMade);
		var line = Keyless.Replace("213.239.242.238", from, StringComparison.Ordinal);

		// Act
		var result = TransferLog.LastRefusal(
			TransferLog.Parse(line), ExampleCom, chosen, shared: true, current: false);

		// Assert
		Assert.Equal(refused, result is Some<TransferEntry>);
	}

	private static Maybe<TransferEntry> Last(string[] lines, bool current = false, bool shared = false)
	{
		ImmutableArray<TransferEntry> entries = TransferLog.Parse(string.Join('\n', lines));
		return TransferLog.LastRefusal(entries, ExampleCom, Use(Hetzner), shared, current);
	}
}

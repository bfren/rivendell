// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.Domain;

/// <summary>
/// What was read from the zone file of another server.
/// </summary>
/// <param name="Serial">The serial of the old zone, which the new one has to follow.</param>
/// <param name="Records">The records to keep. Their IDs are negative, because they are new.</param>
/// <param name="Notes">What was left out of the whole zone.</param>
/// <param name="Found">
/// The records that can't be read, as errors, and what was changed in those that can, as warnings. It says nothing
/// about the rules for a zone, which <see cref="ZoneRules.Validate"/> checks.
/// </param>
public sealed record ImportedZone(
	uint Serial,
	ImmutableArray<Record> Records,
	ImmutableArray<string> Notes,
	Validation Found);

/// <summary>
/// Reads the zone file of another server.
/// </summary>
public static class ZoneImport
{
	private const int MaxStringOctets =
		255;

	// where BIND keeps track of signing, which it also sends in an AXFR
	private const string SigningState =
		"TYPE65534";

	/// <summary>
	/// Read a zone file that <c>named-compilezone</c> has put into its full form: one record on each line, with its
	/// name, TTL, class and type.
	/// </summary>
	/// <param name="zone">The zone's name.</param>
	/// <param name="text">The zone file.</param>
	/// <returns>
	/// The records, without those that Rivendell and BIND generate: the SOA, the zone's own NS records and those from
	/// signing. A failure if there is no SOA record with a serial.
	/// </returns>
	public static Result<ImportedZone> Parse(DomainName zone, string text)
	{
		ImmutableArray<Line> lines =
		[
			.. text
				.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Where(x => !x.StartsWith(';'))
				.Select(Line.Parse),
		];
		var signing = lines.Where(x => IsFromSigning(x.Type)).ToList();
		var (read, failures) = lines
			.Where(x => x.Type != "SOA" && !IsFromSigning(x.Type))
			.Select((x, i) => Read(zone, x, -(i + 1)))
			.Partition();
		var isOwnNameserver = read.ToLookup(x => x.Record.Name == OwnerName.Apex && x.Record.Data is Ns);

		return
			from serial in SerialOf(lines)
			select new ImportedZone(
				serial,
				[.. isOwnNameserver[false].Select(x => x.Record)],
				[
					string.Create(
						F.DisplayCulture,
						$"The SOA record is left out, but the new serial follows the old one, {serial}."),
					.. NameserverNote([.. isOwnNameserver[true].Select(x => RDataText.Render(x.Record.Data))]),
					.. SigningNote(signing),
				],
				new(
					Errors: [.. failures.Select(x => new Problem(M.None, ProblemField.Text, x.ToString()))],
					Warnings: [.. isOwnNameserver[false].SelectMany(x => x.Changes)]));
	}

	private static Result<uint> SerialOf(ImmutableArray<Line> lines) =>
		lines.FirstOrDefault(x => x.Type == "SOA")?.Data.Split(' ') is [_, _, var serial, ..]
			? M.Parse<uint>(serial, CultureInfo.InvariantCulture).ToResult(() => NoSerial())
			: NoSerial();

	private static Failure NoSerial() =>
		R.Fail("There is no SOA record with a serial").WithKind(FailureKind.Invalid);

	private static Result<(Record Record, ImmutableArray<Problem> Changes)> Read(DomainName zone, Line line, long id) =>
		(
			from name in OwnerName.ParseIn(line.Name, zone)
			from ttl in M.Parse<uint>(line.Ttl, CultureInfo.InvariantCulture)
				.ToResult(() => R.Fail("'{Ttl}' is not a TTL", line.Ttl))
			from data in RDataText.Parse(line.Type, line.Data)
			let record = new Record(id, name, RecordTtl.RoundDown(ttl), data, M.None, M.None)
			select (record, Changes(record, ttl, line))
		)
		.MapFailure(x => R
			.Fail("Can't read the record '{Record}': {Reason}", $"{line.Name} {line.Type} {line.Data}", x.ToString())
			.WithKind(FailureKind.Invalid));

	private static ImmutableArray<Problem> Changes(Record record, uint ttl, Line line)
	{
		var changes = ImmutableArray.CreateBuilder<Problem>();
		if (record.Ttl != ttl)
		{
			changes.Add(new(
				record.Id,
				ProblemField.Ttl,
				string.Create(
					F.DisplayCulture,
					$"The TTL was {ttl} seconds, and is changed to the nearest that can be chosen")));
		}

		// longer text has to be in several strings, so there they mean nothing
		if (record.Data is Txt(var text)
			&& Encoding.UTF8.GetByteCount(text) <= MaxStringOctets
			&& RDataToken.Split(line.Data) is Ok<ImmutableArray<RDataToken>>(var strings)
			&& strings.Length > 1)
		{
			changes.Add(new(
				record.Id,
				ProblemField.Data,
				string.Create(
					F.DisplayCulture,
					$"This was {strings.Length} separate strings, which are now joined into one")));
		}

		return changes.ToImmutable();
	}

	private static IEnumerable<string> NameserverNote(ImmutableArray<string> names)
	{
		if (!names.IsEmpty)
		{
			yield return
				"The zone's own nameservers are left out, because the new ones come from the providers: " +
				string.Join(", ", names); // no full stop, because each name ends in one
		}
	}

	private static IEnumerable<string> SigningNote(List<Line> signing)
	{
		if (signing.Count > 0)
		{
			yield return
				$"The DNSSEC records are left out ({string.Join(", ", signing.Select(x => x.Type).Distinct())}), and " +
				"the new zone starts unsigned. If there is a DS record at the registrar, remove it and wait for it " +
				"to age out before you change the nameservers.";
		}
	}

	private static bool IsFromSigning(string type) =>
		type == SigningState || RDataText.IsFromSigning(type);

	private sealed record Line(string Name, string Ttl, string Type, string Data)
	{
		internal static Line Parse(string text)
		{
			// name, TTL, class and type, then the data as it is, as spaces inside quotes matter
			var fields = text.Split([' ', '\t'], 5, StringSplitOptions.RemoveEmptyEntries);
			return new(Field(0), Field(1), Field(3), Field(4));

			string Field(int i) =>
				fields.ElementAtOrDefault(i) ?? string.Empty;
		}
	}
}

// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Domain;

/// <summary>
/// What differs between two versions of a zone.
/// </summary>
/// <param name="Removed">The lines that only the first version has, in its order.</param>
/// <param name="Added">The lines that only the second version has, in its order.</param>
public sealed record ZoneChanges(ImmutableArray<string> Removed, ImmutableArray<string> Added);

/// <summary>
/// Compares two versions of a zone.
/// </summary>
public static class ZoneDiff
{
	// how ZoneFile.Render ends the line that holds the serial
	private const string SerialLine =
		" ; serial";

	/// <summary>
	/// Compare two versions of a zone, each given as its zone file and its records.
	/// </summary>
	/// <remarks>
	/// The serial is left out, because it always differs. The records add what the zone file doesn't hold: a line
	/// for each record that has a comment or a DDNS source. Lines are compared as a set, which is enough because
	/// <see cref="ZoneFile.Render"/> always puts the same zone in the same order.
	/// </remarks>
	/// <param name="before">The first version.</param>
	/// <param name="after">The second version.</param>
	/// <returns>The lines that differ. Both lists are empty if only the serial does, or nothing.</returns>
	public static ZoneChanges Compare(
		(string Text, ImmutableArray<Record> Records) before,
		(string Text, ImmutableArray<Record> Records) after)
	{
		var (first, second) = (Lines(before.Text, before.Records), Lines(after.Text, after.Records));
		return new([.. first.Except(second)], [.. second.Except(first)]);
	}

	private static ImmutableArray<string> Lines(string text, ImmutableArray<Record> records) =>
	[
		.. text
			.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Where(x => !x.EndsWith(SerialLine, StringComparison.Ordinal)),
		.. records
			.Where(x => x.Ddns is Some<string> || x.Comment is Some<string>)
			.Select(Note)
			.Order(StringComparer.Ordinal), // records are saved in no fixed order
	];

	// a comment, as a zone file would hold it, so that it can't be taken for a line of the file
	private static string Note(Record record) =>
		$"; {record.Name} {RDataText.TypeOf(record.Data)} {RDataText.Render(record.Data)}"
		+ record.Ddns.Map(x => $" [DDNS: {x}]").UnwrapOr("")
		+ record.Comment.Map(x => $" {x}").UnwrapOr("");
}

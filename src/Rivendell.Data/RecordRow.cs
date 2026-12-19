// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Domain;
using Wrap;
using Wrap.Linq;

namespace Rivendell.Data;

/// <summary>
/// A record as stored, in the <c>record</c> table and in the JSON of a snapshot.
/// </summary>
/// <param name="Name">The owner name.</param>
/// <param name="Ttl">The TTL in seconds.</param>
/// <param name="Type">The record type.</param>
/// <param name="Data">The data in presentation format.</param>
/// <param name="Ddns">The DDNS source, or <see langword="null"/> for none.</param>
/// <param name="Comment">The comment, or <see langword="null"/> for none.</param>
internal sealed record RecordRow(
	string Name,
	uint Ttl,
	string Type,
	string Data,
	string? Ddns = null,
	string? Comment = null)
{
	/// <summary>
	/// Return a record as it is stored.
	/// </summary>
	/// <param name="record">The record.</param>
	/// <returns>The row, without the ID.</returns>
	internal static RecordRow From(Record record) =>
		new(
			record.Name.Value,
			record.Ttl,
			RDataText.TypeOf(record.Data),
			RDataText.Render(record.Data),
			record.Ddns.OrNull(),
			record.Comment.OrNull());

	/// <summary>
	/// Return the record this row holds.
	/// </summary>
	/// <param name="id">The ID to give it.</param>
	/// <returns>The record, or a failure if the name or data is not valid.</returns>
	internal Result<Record> ToRecord(long id) =>
		from name in OwnerName.Parse(Name)
		from data in RDataText.Parse(Type, Data)
		select new Record(id, name, Ttl, data, Ddns.ToMaybe(), Comment.ToMaybe());
}

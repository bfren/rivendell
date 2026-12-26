// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// View model for the page that imports a zone.
/// </summary>
/// <param name="Form">The form to paste the zone file into.</param>
/// <param name="Preview">What was read from it, once it could be.</param>
public sealed record ImportPage(FormModel Form, Maybe<ImportPreview> Preview);

/// <summary>
/// A zone that could be imported.
/// </summary>
/// <param name="Notes">What was left out, and what BIND said about the file.</param>
/// <param name="Save">
/// The form that saves the records that are ticked, or <c>None</c> if there are errors that choosing others can't
/// avoid.
/// </param>
/// <param name="Groups">The records, grouped by type.</param>
public sealed record ImportPreview(
	ImmutableArray<string> Notes,
	Maybe<FormModel> Save,
	ImmutableArray<RecordGroup> Groups);

/// <summary>
/// The form that adds a zone from another server's zone file.
/// </summary>
public static class ImportForm
{
	/// <summary>
	/// The ID of the form that saves the zone, which the box beside each record belongs to.
	/// </summary>
	public const string SaveId =
		"import";

	/// <summary>
	/// The name that the boxes beside the records are sent with.
	/// </summary>
	public const string Keep =
		"records";

	private const string Save =
		"save";

	/// <summary>
	/// Return the form.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The page, or a failure if the database can't be read.</returns>
	public static Task<Result<ImportPage>> ViewAsync(EditorDeps deps, CancellationToken ct) =>
		from providers in deps.Providers(ct)
		select new ImportPage(NewForm(providers, FormValues.Empty), M.None);

	/// <summary>
	/// Preview a zone, or save it if that is what was sent: the preview holds a form that does.
	/// </summary>
	/// <param name="values">What was typed.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The preview, or the new zone's page to go to, or the form again if there are errors, or a failure if the
	/// database can't be read.
	/// </returns>
	public static Task<Result<Submitted<ImportPage>>> SendAsync(
		FormValues values,
		EditorDeps deps,
		CancellationToken ct) =>
		from providers in deps.Providers(ct)
		from zones in deps.Zones(ct)
		from submitted in SubmitAsync(
			ReadAsync(ReadForm(providers, zones, values), values, deps, ct),
			NewForm(providers, values),
			values,
			deps)
		select submitted;

	private static async Task<Result<Submitted<ImportPage>>> SubmitAsync(
		Task<Result<Imported>> reading,
		FormModel form,
		FormValues values,
		EditorDeps deps) =>
		await reading switch
		{
			Ok<Imported>(var read) => await SubmitAsync(read, form, values, deps),
			Failure failure => Refused(form, failure, M.None),
		};

	private static async Task<Submitted<ImportPage>> SubmitAsync(
		Imported read,
		FormModel form,
		FormValues values,
		EditorDeps deps)
	{
		var preview = new ImportPreview(
			read.Notes,
			read.CanChoose ? SaveForm(read.Zone, values, !read.Found.Errors.IsEmpty) : M.None,
			Groups(read));
		if (!read.Found.Errors.IsEmpty)
		{
			return new Again<ImportPage>(new(
				form.With(read.Found.Errors.Where(x => x.RecordId is None)),
				preview));
		}

		if (values[Save] != Form.Ticked)
		{
			return new Preview<ImportPage>(new(form, preview));
		}

		// it would publish an empty zone, which is only what was meant if the file had no records either
		if (read.Zone.Records.IsEmpty && !read.All.IsEmpty)
		{
			return new Again<ImportPage>(new(
				form.With([new(M.None, Keep, "Nothing was imported, because no records are ticked")]),
				preview));
		}

		return await deps.Publish(new AddZone(read.Zone, PublishReason.Import)) switch
		{
			Ok<Published>(var added) => new Done<ImportPage>(Links.Zone(added.Zones[0].Id)),
			Failure failure => Refused(form, ZoneForms.NameInUse(failure, "zone"), preview),
		};
	}

	private static Again<ImportPage> Refused(FormModel form, Failure failure, Maybe<ImportPreview> preview) =>
		new(new(form.With(Problems.In(failure)), preview));

	private static Result<(Zone Zone, string Text)> ReadForm(
		ImmutableArray<Provider> providers,
		ImmutableArray<Zone> zones,
		FormValues values)
	{
		var zone = ZoneForms.ReadNew(providers, values);
		var taken = zone.IsOkAnd(x => zones.Any(z => z.Name == x.Name));
		return Form.All(
			[
				.. zone is Failure failure ? Problems.In(failure) : [],
				.. taken ? [ZoneForms.Taken("zone")] : ImmutableArray<Problem>.Empty,
				.. Form.Check(ProblemField.Text, values.Required(ProblemField.Text)),
			],
			() => zone.Map(x => (x, values[ProblemField.Text]))); // not trimmed: a space at the start has a meaning
	}

	private static Task<Result<Imported>> ReadAsync(
		Result<(Zone Zone, string Text)> form,
		FormValues values,
		EditorDeps deps,
		CancellationToken ct) =>
		from sent in form.AsTask()
		from compiled in deps.Compile(sent.Zone.Name, sent.Text, ct)
		from imported in Form.All(
			compiled.Passed ? [] : compiled.Messages.Select(x => new Problem(M.None, ProblemField.Text, x)),
			() => ZoneImport.Parse(sent.Zone.Name, compiled.Text)).AsTask()
		let zone = sent.Zone with { Serial = imported.Serial, Records = Kept(imported.Records, values) }
		let rules = ZoneRules.Validate(zone)
		let errors = imported.Found.Errors.AddRange(rules.Errors)
		from refused in errors.IsEmpty ? CheckAsync(zone, deps, ct) : R.Wrap(errors).AsTask()
		select new Imported(
			zone,
			imported.Records,
			imported.Notes.AddRange(compiled.Messages),
			new Validation(refused, [.. imported.Found.Warnings, .. rules.Warnings]),
			CanChoose: errors.All(x => x.RecordId is Some<long>));

	// every record until the preview has been seen, then those that are ticked: a browser doesn't send the others
	private static ImmutableArray<Record> Kept(ImmutableArray<Record> records, FormValues values)
	{
		if (values[Save] != Form.Ticked)
		{
			return records;
		}

		var ticked = values.Items(Keep).ToHashSet();
		return [.. records.Where(x => ticked.Contains(Form.Text(x.Id)))];
	}

	// publishing does this too, but it would refuse the zone only after the preview had said that it was fine
	private static Task<Result<ImmutableArray<Problem>>> CheckAsync(
		Zone zone,
		EditorDeps deps,
		CancellationToken ct) =>
		from check in deps.Check(zone.Name, ZoneFile.Render(zone), ct)
		select check.Passed
			? ImmutableArray<Problem>.Empty
			: [new(M.None, string.Empty, check.Output)];

	// the records are not saved yet, so there is nothing to edit or delete, only to choose
	private static ImmutableArray<RecordGroup> Groups(Imported read)
	{
		var kept = read.Zone.Records.Select(x => x.Id).ToHashSet();
		return
		[
			.. ZonePages.Groups(read.Zone with { Records = read.All }, read.Found, M.None, recordId: 0)
				.Select(x => x with { Rows = [.. x.Rows.Select(row => Row(x.Type, row))] }),
		];

		RecordRow Row(string type, RecordRow row) =>
			row with
			{
				Actions = M.None,
				Keep = read.CanChoose
					? row.Id.Map(id => new Choice(
						Form.Text(id), $"Import the {type} record at {row.Name}", kept.Contains(id)))
					: M.None,
			};
	}

	private static FormModel NewForm(ImmutableArray<Provider> providers, FormValues values) =>
		new(
			"Import a zone",
			Links.ImportZone,
			"Preview",
			Links.Zones,
			[
				ZoneForms.NameField(values),
				Form.Providers(providers, values),
				new(ProblemField.Text, "Zone file", FieldKind.Lines, values[ProblemField.Text])
				{
					Hint =
						"Paste a zone file, or what an AXFR gives, such as FreeDNS's axfr view. It must include the " +
						"SOA record. Nothing is saved until you have seen a preview.",
				},
			])
		{
			Warnings = ZoneForms.ProvidersWarning(providers),
		};

	// holds what was previewed, so what is typed into the other form afterwards can't be saved unseen
	private static FormModel SaveForm(Zone zone, FormValues values, bool hasErrors) =>
		new(
			$"Preview of {ZonePages.Display(zone.Name)}",
			Links.ImportZone,
			"Import",
			Links.Zones,
			[
				Hidden(ProblemField.Name, values[ProblemField.Name]),
				Hidden(ProblemField.Providers, values[ProblemField.Providers]),
				Hidden(ProblemField.Text, values[ProblemField.Text]),
				Hidden(Save, Form.Ticked),
			])
		{
			Id = SaveId,
			Warnings = hasErrors
				? [
					"This can't be imported because of the problems shown in red. Untick the records that they are " +
						"about, or change the zone file above and preview it again.",
				]
				: [],
		};

	private static FormField Hidden(string key, string value) =>
		new(key, string.Empty, FieldKind.Hidden, value);

	// the zone has only the records to keep, and CanChoose is whether keeping others could put its errors right
	private sealed record Imported(
		Zone Zone,
		ImmutableArray<Record> All,
		ImmutableArray<string> Notes,
		Validation Found,
		bool CanChoose);
}

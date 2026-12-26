// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.App;

/// <summary>
/// View model for a zone's page.
/// </summary>
/// <param name="Name">The name, without its trailing dot.</param>
/// <param name="Serial">The serial.</param>
/// <param name="DefaultTtl">The default TTL.</param>
/// <param name="Providers">The names of its providers.</param>
/// <param name="Pending">Whether BIND has yet to be told about a change.</param>
/// <param name="Status">What the last status check found.</param>
/// <param name="Notices">Why to look at how the zone is set up at a provider, each with a link to the steps.</param>
/// <param name="Problems">Problems with the whole zone.</param>
/// <param name="Links">The other pages about the zone.</param>
/// <param name="AddUrl">The form that adds a record.</param>
/// <param name="Add">That form, if it is open.</param>
/// <param name="Groups">The records, grouped by type.</param>
public sealed record ZonePage(
	string Name,
	string Serial,
	string DefaultTtl,
	string Providers,
	bool Pending,
	StatusCard Status,
	ImmutableArray<PageLink> Notices,
	ImmutableArray<string> Problems,
	ImmutableArray<PageLink> Links,
	string AddUrl,
	Maybe<FormModel> Add,
	ImmutableArray<RecordGroup> Groups);

/// <summary>
/// A link to a page.
/// </summary>
/// <param name="Label">What to call it.</param>
/// <param name="Url">The page.</param>
/// <param name="Danger">Whether it leads to something that can't be undone.</param>
public sealed record PageLink(string Label, string Url, bool Danger = false);

/// <summary>
/// The records of one type.
/// </summary>
/// <param name="Type">The type.</param>
/// <param name="Rows">The records, in order of name.</param>
public sealed record RecordGroup(string Type, ImmutableArray<RecordRow> Rows);

/// <summary>
/// One record.
/// </summary>
/// <param name="Name">The name, relative to the zone.</param>
/// <param name="FullName">The whole name, without its trailing dot.</param>
/// <param name="Ttl">The TTL.</param>
/// <param name="Data">The data.</param>
/// <param name="Note">Where the record comes from, if it is generated, and any comment.</param>
/// <param name="Ddns">Whether its address is kept up to date by DDNS.</param>
/// <param name="Actions">How to change it, or <c>None</c> if it is read-only.</param>
public sealed record RecordRow(
	string Name,
	string FullName,
	string Ttl,
	string Data,
	string Note,
	bool Ddns,
	Maybe<RecordActions> Actions)
{
	/// <summary>
	/// Gets what stopped a change from being saved.
	/// </summary>
	public ImmutableArray<string> Errors { get; init; } =
		[];

	/// <summary>
	/// Gets what may be wrong with it, although it is published.
	/// </summary>
	public ImmutableArray<string> Warnings { get; init; } =
		[];

	/// <summary>
	/// Gets the record's ID, or <c>None</c> if it is generated.
	/// </summary>
	public Maybe<long> Id { get; init; }

	/// <summary>
	/// Gets the box that chooses whether to import it, or <c>None</c> if there is nothing to choose.
	/// </summary>
	public Maybe<Choice> Keep { get; init; }

	/// <summary>
	/// Gets the form that edits it, if it is open.
	/// </summary>
	public Maybe<FormModel> Form { get; init; }
}

/// <summary>
/// How to change a record.
/// </summary>
/// <param name="Place">The ID of the element that the record is in, where its form opens.</param>
/// <param name="EditUrl">The form that edits it.</param>
/// <param name="DeleteUrl">Where to send a request to delete it.</param>
/// <param name="Confirm">What to ask before deleting it.</param>
public sealed record RecordActions(string Place, string EditUrl, string DeleteUrl, string Confirm);

/// <summary>
/// View model for a zone file, or what checking it found.
/// </summary>
/// <param name="Title">What it is.</param>
/// <param name="Text">The text.</param>
/// <param name="Passed">Whether the check passed, if it is one.</param>
/// <param name="BackUrl">The zone's page.</param>
public sealed record ZoneTextModel(string Title, string Text, Maybe<bool> Passed, string BackUrl);

/// <summary>
/// The pages that show a zone.
/// </summary>
public static class ZonePages
{
	/// <summary>
	/// Return a zone's page.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The view model, or a failure if there is no such zone or it can't be read.</returns>
	public static Task<Result<ZonePage>> ViewAsync(long zoneId, EditorDeps deps, CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from pending in deps.Pending(ct)
		let seen = deps.Seen(zoneId)
		from setups in ProviderSetups.AllAsync(zone, seen, deps, ct)
		select Page(zone, pending.Contains(zone.Name), seen, setups, M.None, RecordForm.NewId, []);

	/// <summary>
	/// Return a zone's file.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>The view model, or a failure if there is no such zone or it can't be read.</returns>
	public static Task<Result<ZoneTextModel>> FileAsync(long zoneId, EditorDeps deps, CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from text in R.Try(() => ZoneFile.Render(zone)).AsTask()
		select new ZoneTextModel($"Zone file for {Display(zone.Name)}", text, M.None, Links.Zone(zoneId));

	/// <summary>
	/// Check a zone's file, as publishing it does.
	/// </summary>
	/// <param name="zoneId">The zone's ID.</param>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The view model, whether or not the check passed, or a failure if there is no such zone or it can't be checked.
	/// </returns>
	public static Task<Result<ZoneTextModel>> CheckAsync(long zoneId, EditorDeps deps, CancellationToken ct) =>
		from zone in deps.Zone(zoneId, ct)
		from text in R.Try(() => ZoneFile.Render(zone)).AsTask()
		from check in deps.Check(zone.Name, text, ct)
		select new ZoneTextModel(
			$"Check of {Display(zone.Name)}", check.Output, check.Passed, Links.Zone(zoneId));

	/// <summary>
	/// Return a zone name for people to read.
	/// </summary>
	/// <param name="name">The name.</param>
	/// <returns>The name, without its trailing dot.</returns>
	internal static string Display(DomainName name) =>
		name.Value.TrimEnd('.');

	/// <summary>
	/// Return the view model of a zone's page, with a form open on it or not.
	/// </summary>
	/// <param name="zone">The zone.</param>
	/// <param name="pending">Whether BIND has yet to be told about a change.</param>
	/// <param name="seen">What the last status check found.</param>
	/// <param name="setups">How to set the zone up at each provider.</param>
	/// <param name="form">The form that is open.</param>
	/// <param name="recordId">The record it edits, or <see cref="RecordForm.NewId"/>.</param>
	/// <param name="refused">What stopped a change from being saved.</param>
	/// <returns>The view model.</returns>
	internal static ZonePage Page(
		Zone zone,
		bool pending,
		Maybe<Observation> seen,
		ImmutableArray<ProviderSetup> setups,
		Maybe<FormModel> form,
		long recordId,
		ImmutableArray<Problem> refused)
	{
		var found = ZoneRules.Validate(zone);
		return new(
			Display(zone.Name),
			Form.Text(zone.Serial),
			Form.Duration(zone.DefaultTtl),
			string.Join(", ", zone.Providers.Select(x => x.Provider.Name)),
			pending,
			StatusView.Card(zone, seen),
			Notices: [.. setups.FilterMap(x => x.Notice.Map(text => new PageLink(text, Links.Setup(zone.Id, x.Id))))],
			Problems: [.. found.Errors.Where(x => x.RecordId is None).Select(x => x.Message)],
			Links:
			[
				new("AXFR", Links.Zone(zone.Id, "/file")),
				new("Check", Links.Zone(zone.Id, "/check")),
				new("History", Links.Zone(zone.Id, "/history")),
				new("Settings", Links.Settings(zone.Id)),
				new("Remove", Links.Zone(zone.Id, "/remove"), Danger: true),
			],
			AddUrl: Links.Record(zone.Id, RecordForm.NewId),
			Add: recordId == RecordForm.NewId ? form : M.None,
			Groups(zone, found with { Errors = [.. found.Errors, .. refused] }, form, recordId));
	}

	/// <summary>
	/// Return a zone's records, with the nameservers that come from its providers.
	/// </summary>
	/// <param name="zone">The zone.</param>
	/// <param name="found">The problems to show beside the records they are about.</param>
	/// <param name="form">The form that is open.</param>
	/// <param name="recordId">The record it edits, which shows its own errors, or an ID that no record has.</param>
	/// <returns>The records, grouped by type.</returns>
	internal static ImmutableArray<RecordGroup> Groups(
		Zone zone,
		Validation found,
		Maybe<FormModel> form,
		long recordId)
	{
		var errors = found.Errors.ToLookup(x => x.RecordId, x => x.Message);
		var warnings = found.Warnings.ToLookup(x => x.RecordId, x => x.Message);

		var rows = zone.Records
			.Select(x => (
				Type: RDataText.TypeOf(x.Data),
				Row: Row(zone, x) with
				{
					Errors = x.Id == recordId ? [] : [.. errors[x.Id].Distinct()],
					Warnings = [.. warnings[x.Id]],
					Form = x.Id == recordId ? form : M.None,
				}))
			.OrderBy(x => x.Row.Name, StringComparer.Ordinal)
			.ThenBy(x => x.Row.Data, StringComparer.Ordinal);

		return
		[
			.. Nameservers(zone).Concat(rows)
				.GroupBy(x => x.Type, x => x.Row)
				// those with fields of their own come in the order of the form, then the rest, and nameservers last
				// (#112)
				.OrderBy(x => x.Key == "NS")
				.ThenBy(x => RecordForm.Types.IndexOf(x.Key) is >= 0 and var i ? i : RecordForm.Types.Length)
				.ThenBy(x => x.Key, StringComparer.Ordinal)
				.Select(x => new RecordGroup(x.Key, [.. x])),
		];
	}

	private static IEnumerable<(string Type, RecordRow Row)> Nameservers(Zone zone) =>
		from provider in zone.Providers.Select(x => x.Provider)
		from name in provider.NsNames
		select ("NS", new RecordRow(
			OwnerName.Apex.Value,
			Display(zone.Name),
			Form.Duration(ZoneFile.ApexNsTtl),
			name.Value,
			$"From {provider.Name}",
			Ddns: false,
			Actions: M.None));

	private static RecordRow Row(Zone zone, Record record)
	{
		var url = Links.Record(zone.Id, record.Id);
		var type = RDataText.TypeOf(record.Data);
		return new(
			record.Name.Value,
			record.Name.In(zone.Name).TrimEnd('.'),
			Form.Duration(record.Ttl),
			record.Data is Txt(var text) ? text : RDataText.Render(record.Data),
			record.Comment.UnwrapOr(string.Empty),
			record.Ddns is Some<string>,
			new RecordActions(
				RecordForm.PlaceOf(record.Id), url, url + "/delete", $"Delete the {type} record at {record.Name}?"))
		{
			Id = record.Id,
		};
	}
}

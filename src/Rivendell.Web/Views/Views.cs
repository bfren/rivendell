// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin.Plume;
using Rivendell.App;
using Wrap;

namespace Rivendell.Web;

/// <summary>
/// The HTML of each page. The templates have no logic: they print a view model (design §4.11).
/// </summary>
internal static partial class Views
{
	public static Html Error(int status, string message) =>
		Layout(ErrorBody(status, message));

	public static Html Form(FormModel form) =>
		Layout(FormCard(form));

	public static Html History(HistoryPage page) =>
		Layout(HistoryBody(page));

	public static Html Import(ImportPage page) =>
		Layout(ImportBody(page));

	public static Html Providers(ProviderListModel list) =>
		Layout(ProvidersBody(list));

	public static Html Status(StatusModel status) =>
		Layout(StatusBody(status));

	public static Html Zone(ZonePage page) =>
		Layout(ZoneBody(page));

	public static Html ZoneText(ZoneTextModel page) =>
		Layout(ZoneTextBody(page));

	public static Html Zones(ZoneListModel list) =>
		Layout(ZonesBody(list));

	// what htmx does with an error, even if what asked would only swap a row: the reply has no such row in it
	private const string WholePage =
		"target:#main select:#main replace:false";

	// links and fields inside swap only the element, and leave the rest of the page as it is (#75)
	private static Html InPlace(Maybe<string> place) =>
		place is Some<string>(var id)
			? H.Of($" id=\"{id}\" hx-target:inherited=\"#{id}\" hx-select:inherited=\"#{id}\"")
			: Html.Empty;

	// saving can change anything on the page. The address becomes that of the page that saving goes to, in case the form
	// was opened as a page of its own
	private static Html Saves(FormModel form) =>
		form.Place is Some<string>
			? H.Of($" hx-post=\"{form.Url}\" hx-target=\"#main\" hx-select=\"#main\" hx-replace-url=\"true\"")
			: Html.Empty;

	[Template("layout")]
	private static partial Html Layout(Html body);

	[Template("copy")]
	private static partial Html Copy(string value, string label, string icon);

	[Template("empty")]
	private static partial Html EmptyBody(EmptyList empty);

	[Template("error")]
	private static partial Html ErrorBody(int status, string message);

	[Template("form")]
	private static partial Html FormCard(FormModel form);

	[Template("form-body")]
	private static partial Html FormBody(FormModel form);

	private static Html Field(FormField field) =>
		Field(field, field.Problems.IsEmpty ? "" : " is-invalid");

	[Template("field")]
	private static partial Html Field(FormField field, string invalid);

	[Template("history")]
	private static partial Html HistoryBody(HistoryPage page);

	[Template("import")]
	private static partial Html ImportBody(ImportPage page);

	[Template("no-user")]
	public static partial Html NoUser();

	[Template("open-link")]
	private static partial Html OpenLink(string css, string url, string label, string place);

	[Template("pill")]
	private static partial Html Pill(StatusPill pill);

	[Template("providers")]
	private static partial Html ProvidersBody(ProviderListModel list);

	[Template("setup")]
	private static partial Html Setup(ProviderSetup setup);

	[Template("status")]
	private static partial Html StatusBody(StatusModel status);

	[Template("zone")]
	private static partial Html ZoneBody(ZonePage page);

	[Template("zone-group")]
	private static partial Html ZoneGroup(RecordGroup group);

	[Template("zone-row")]
	private static partial Html ZoneRow(RecordRow row);

	[Template("zone-text")]
	private static partial Html ZoneTextBody(ZoneTextModel page);

	[Template("zones")]
	private static partial Html ZonesBody(ZoneListModel list);
}

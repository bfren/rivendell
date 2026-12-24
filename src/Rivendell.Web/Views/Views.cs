// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin.Plume;
using Rivendell.App;
using Wrap;

namespace Rivendell.Web;

/// <summary>
/// The HTML of each page. The templates have no logic: they print a view model. The user is whoever is
/// logged in, whose name is in the menu. Every reply is a whole page, and htmx takes out the part that it
/// needs, so there are no fragments to keep in step (#68).
/// </summary>
internal static partial class Views
{
	public static Html Activity(ActivityPage page, string user) =>
		Layout(ActivityBody(page), user);

	public static Html Changes(ChangesPage page, string user) =>
		Layout(ChangesBody(page), user);

	public static Html Error(int status, string message, string user) =>
		Layout(ErrorBody(status, message), user);

	public static Html Form(FormModel form, string user) =>
		Layout(FormCard(form), user);

	public static Html History(HistoryPage page, string user) =>
		Layout(HistoryBody(page), user);

	public static Html Import(ImportPage page, string user) =>
		Layout(ImportBody(page), user);

	public static Html Providers(ProviderListModel list, string user) =>
		Layout(ProvidersBody(list), user);

	public static Html Settings(SettingsPage page, string user) =>
		Layout(SettingsBody(page), user);

	public static Html Status(StatusModel status, string user) =>
		Layout(StatusBody(status), user);

	public static Html Zone(ZonePage page, string user) =>
		Layout(ZoneBody(page), user);

	public static Html ZoneText(ZoneTextModel page, string user) =>
		Layout(ZoneTextBody(page), user);

	public static Html Zones(ZoneListModel list, string user) =>
		Layout(ZonesBody(list), user);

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

	// for a page that has the form's title in its header
	private static FormModel Untitled(FormModel form) =>
		form with { Title = "" };

	[Template("layout")]
	private static partial Html Layout(Html body, string user);

	[Template("activity")]
	private static partial Html ActivityBody(ActivityPage page);

	[Template("alert-row")]
	private static partial Html AlertRow(AlertRow row);

	[Template("changes")]
	private static partial Html ChangesBody(ChangesPage page);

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

	[Template("logo")]
	private static partial Html Logo();

	[Template("no-user")]
	public static partial Html NoUser();

	[Template("not-told")]
	private static partial Html NotTold();

	[Template("open-link")]
	private static partial Html OpenLink(string css, string url, string label, string place);

	[Template("pager")]
	private static partial Html PageLinks(Pager pager);

	[Template("pill")]
	private static partial Html Pill(StatusPill pill);

	[Template("providers")]
	private static partial Html ProvidersBody(ProviderListModel list);

	[Template("settings")]
	private static partial Html SettingsBody(SettingsPage page);

	[Template("setup")]
	private static partial Html Setup(ProviderSetup setup);

	[Template("status")]
	private static partial Html StatusBody(StatusModel status);

	[Template("status-row")]
	private static partial Html StatusRow(StatusRow row);

	[Template("tick")]
	private static partial Html Tick(string meaning);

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

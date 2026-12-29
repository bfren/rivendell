// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Globalization;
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
		Page(ActivityBody(page), user, "Activity");

	public static Html Backups(BackupsPage page, string user) =>
		Page(BackupsBody(page), user, "Backups");

	public static Html Changes(ChangesPage page, string user) =>
		Page(ChangesBody(page), user, page.Title, "Zones");

	public static Html Error(int status, string message, string user) =>
		Page(ErrorBody(status, message), user, $"Error {Convert.ToString(status, CultureInfo.InvariantCulture)}");

	public static Html History(HistoryPage page, string user) =>
		Page(HistoryBody(page), user, $"History of {page.Name}", "Zones");

	public static Html Import(ImportPage page, string user) =>
		Page(ImportBody(page), user, page.Form.Title, "Zones");

	public static Html ProviderForm(FormModel form, string user) =>
		Page(FormCard(form), user, form.Subject.UnwrapOr(form.Title), "Providers");

	public static Html Providers(ProviderListModel list, string user) =>
		Page(ProvidersBody(list), user, "Providers");

	public static Html Settings(SettingsPage page, string user) =>
		Page(SettingsBody(page), user, page.Form.Title, "Zones");

	public static Html Status(StatusModel status, string user) =>
		Page(StatusBody(status), user, "Status");

	public static Html Zone(ZonePage page, string user) =>
		Page(ZoneBody(page), user, page.Name, "Zones");

	public static Html ZoneForm(FormModel form, string user) =>
		Page(FormCard(form), user, form.Title, "Zones");

	public static Html ZoneText(ZoneTextModel page, string user) =>
		Page(ZoneTextBody(page), user, page.Title, "Zones");

	public static Html Zones(ZoneListModel list, string user) =>
		Page(ZonesBody(list), user, list.Title);

	// the title goes from the page to its section, so that a narrow tab still says which page it is (#223)
	private static Html Page(Html body, string user, params string[] title) =>
		Layout(body, string.Join(" | ", [.. title, "Rivendell"]), user);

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

	[Template("Activity/Index")]
	private static partial Html ActivityBody(ActivityPage page);

	[Template("Backups/Index")]
	private static partial Html BackupsBody(BackupsPage page);

	[Template("Providers/Index")]
	private static partial Html ProvidersBody(ProviderListModel list);

	[Template("Shared/Copy")]
	private static partial Html Copy(string value, string label, string icon);

	[Template("Shared/Empty")]
	private static partial Html EmptyBody(EmptyList empty);

	[Template("Shared/Error")]
	private static partial Html ErrorBody(int status, string message);

	[Template("Shared/Forms/Body")]
	private static partial Html FormBody(FormModel form);

	[Template("Shared/Forms/Card")]
	private static partial Html FormCard(FormModel form);

	private static Html Field(FormField field) =>
		Field(field, field.Problems.IsEmpty ? "" : " is-invalid");

	[Template("Shared/Forms/Field")]
	private static partial Html Field(FormField field, string invalid);

	[Template("Shared/Layout")]
	private static partial Html Layout(Html body, string title, string user);

	[Template("Shared/Logo")]
	private static partial Html Logo();

	[Template("Shared/NoUser")]
	public static partial Html NoUser();

	[Template("Shared/Pager")]
	private static partial Html PageLinks(Pager pager);

	[Template("Shared/Pill")]
	private static partial Html Pill(StatusPill pill);

	[Template("Shared/SetupStep")]
	private static partial Html Step(SetupStep step);

	[Template("Status/AlertRow")]
	private static partial Html AlertRow(AlertRow row);

	[Template("Status/Index")]
	private static partial Html StatusBody(StatusModel status);

	[Template("Status/Row")]
	private static partial Html StatusRow(StatusRow row);

	[Template("Zones/Changes")]
	private static partial Html ChangesBody(ChangesPage page);

	[Template("Zones/Group")]
	private static partial Html ZoneGroup(RecordGroup group);

	[Template("Zones/History")]
	private static partial Html HistoryBody(HistoryPage page);

	[Template("Zones/Import")]
	private static partial Html ImportBody(ImportPage page);

	[Template("Zones/Index")]
	private static partial Html ZonesBody(ZoneListModel list);

	[Template("Zones/NotTold")]
	private static partial Html NotTold();

	[Template("Zones/OpenLink")]
	private static partial Html OpenLink(string css, string url, string label, string place);

	[Template("Zones/Row")]
	private static partial Html ZoneRow(RecordRow row);

	[Template("Zones/Settings")]
	private static partial Html SettingsBody(SettingsPage page);

	[Template("Zones/Setup")]
	private static partial Html Setup(ProviderSetup setup);

	[Template("Zones/Text")]
	private static partial Html ZoneTextBody(ZoneTextModel page);

	[Template("Zones/Tick")]
	private static partial Html Tick(string meaning);

	[Template("Zones/Zone")]
	private static partial Html ZoneBody(ZonePage page);
}

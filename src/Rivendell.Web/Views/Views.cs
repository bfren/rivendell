// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin.Plume;
using Rivendell.App;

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

	[Template("layout")]
	private static partial Html Layout(Html body);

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

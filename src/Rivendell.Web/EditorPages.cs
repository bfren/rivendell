// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin;
using Merlin.Domain;
using Merlin.Replies;
using Rivendell.App;
using Wrap;
using Wrap.Linq;

namespace Rivendell.Web;

/// <summary>
/// Adapter handlers for the zone, record and provider pages. The address that shows a form is also where it is sent, so
/// reloading the page after a form was refused shows the form again.
/// </summary>
/// <remarks>
/// Each reads its own route values, and doesn't leave it to a helper, so that Merlin can check them against the route
/// when the app is built.
/// </remarks>
internal static class EditorPages
{
	public static HandlerAsync Zones(EditorDeps deps) => req =>
		from number in req.QueryOrNone<int>("page")
		from provider in req.QueryOrNone<long>("provider")
		from list in ZoneList.ViewAsync(number.UnwrapOr(1), provider, deps, req.Cancellation)
		from reply in Reply.Html(Views.Zones(list, Guard.UserName(req)))
		select reply;

	public static HandlerAsync NewZone(EditorDeps deps) => req =>
		from form in ZoneForms.NewAsync(deps, req.Cancellation)
		from reply in Reply.Html(Views.ZoneForm(form, Guard.UserName(req)))
		select reply;

	public static HandlerAsync AddZone(EditorDeps deps) => req =>
		from values in Parse.FormAsync(req)
		from submitted in ZoneForms.AddAsync(values, deps, req.Cancellation)
		from reply in Respond.Submitted(submitted, x => Views.ZoneForm(x, Guard.UserName(req)))
		select reply;

	public static HandlerAsync ImportZone(EditorDeps deps) => req =>
		from page in ImportForm.ViewAsync(deps, req.Cancellation)
		from reply in Reply.Html(Views.Import(page, Guard.UserName(req)))
		select reply;

	public static HandlerAsync SendImport(EditorDeps deps) => req =>
		from values in Parse.FormAsync(req)
		from submitted in ImportForm.SendAsync(values, deps, req.Cancellation)
		from reply in Respond.Submitted(submitted, x => Views.Import(x, Guard.UserName(req)))
		select reply;

	public static HandlerAsync Zone(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from page in ZonePages.ViewAsync(zone, deps, req.Cancellation)
		from reply in Reply.Html(Views.Zone(page, Guard.UserName(req)))
		select reply;

	public static HandlerAsync ZoneFile(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from page in ZonePages.FileAsync(zone, deps, req.Cancellation)
		from reply in Reply.Html(Views.ZoneText(page, Guard.UserName(req)))
		select reply;

	public static HandlerAsync CheckZone(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from page in ZonePages.CheckAsync(zone, deps, req.Cancellation)
		from reply in Reply.Html(Views.ZoneText(page, Guard.UserName(req)))
		select reply;

	public static HandlerAsync History(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from number in req.QueryOrNone<int>("page")
		from page in HistoryPages.ViewAsync(zone, number.UnwrapOr(1), deps, req.Cancellation)
		from reply in Reply.Html(Views.History(page, Guard.UserName(req)))
		select reply;

	public static HandlerAsync Run(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from snapshot in req.Route<long>("snapshot")
		from number in req.QueryOrNone<int>("page")
		from page in HistoryPages.RunAsync(zone, snapshot, number.UnwrapOr(1), deps, req.Cancellation)
		from reply in Reply.Html(Views.History(page, Guard.UserName(req)))
		select reply;

	public static HandlerAsync Snapshot(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from snapshot in req.Route<long>("snapshot")
		from page in HistoryPages.FileAsync(zone, snapshot, deps, req.Cancellation)
		from reply in Reply.Html(Views.ZoneText(page, Guard.UserName(req)))
		select reply;

	public static HandlerAsync Changes(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from snapshot in req.Route<long>("snapshot")
		from start in req.Route<long>("from")
		from page in HistoryPages.ChangesAsync(zone, start, snapshot, deps, req.Cancellation)
		from reply in Reply.Html(Views.Changes(page, Guard.UserName(req)))
		select reply;

	public static HandlerAsync Restoration(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from snapshot in req.Route<long>("snapshot")
		from form in HistoryPages.RestorationAsync(zone, snapshot, deps, req.Cancellation)
		from reply in Reply.Html(Views.ZoneForm(form, Guard.UserName(req)))
		select reply;

	public static HandlerAsync RestoreSnapshot(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from snapshot in req.Route<long>("snapshot")
		from submitted in HistoryPages.RestoreAsync(zone, snapshot, deps, req.Cancellation)
		from reply in Respond.Submitted(submitted, x => Views.ZoneForm(x, Guard.UserName(req)))
		select reply;

	public static HandlerAsync Settings(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from page in ZoneForms.SettingsAsync(zone, deps, req.Cancellation)
		from reply in Reply.Html(Views.Settings(page, Guard.UserName(req)))
		select reply;

	public static HandlerAsync SaveSettings(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from values in Parse.FormAsync(req)
		from submitted in ZoneForms.SaveSettingsAsync(zone, values, deps, req.Cancellation)
		from reply in Respond.Submitted(submitted, x => Views.Settings(x, Guard.UserName(req)))
		select reply;

	public static HandlerAsync ZoneKey(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from provider in req.Route<long>("provider")
		from form in ProviderSetups.KeyAsync(zone, provider, deps, req.Cancellation)
		from reply in Reply.Html(Views.ZoneForm(form, Guard.UserName(req)))
		select reply;

	public static HandlerAsync SaveZoneKey(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from provider in req.Route<long>("provider")
		from values in Parse.FormAsync(req)
		from submitted in ProviderSetups.SaveKeyAsync(zone, provider, values, deps, req.Cancellation)
		from reply in Respond.Submitted(submitted, x => Views.ZoneForm(x, Guard.UserName(req)))
		select reply;

	public static HandlerAsync Removal(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from form in ZoneForms.RemovalAsync(zone, deps, req.Cancellation)
		from reply in Reply.Html(Views.ZoneForm(form, Guard.UserName(req)))
		select reply;

	public static HandlerAsync RemoveZone(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from values in Parse.FormAsync(req)
		from submitted in ZoneForms.RemoveAsync(zone, values, deps, req.Cancellation)
		from reply in Respond.Submitted(submitted, x => Views.ZoneForm(x, Guard.UserName(req)))
		select reply;

	/// <summary>
	/// The query holds what has been typed so far, when the form is loaded again for another type.
	/// </summary>
	public static HandlerAsync NewRecord(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from page in RecordForm.ViewAsync(zone, RecordForm.NewId, Parse.Query(req), deps, req.Cancellation)
		from reply in Reply.Html(Views.Zone(page, Guard.UserName(req)))
		select reply;

	public static HandlerAsync AddRecord(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from values in Parse.FormAsync(req)
		from submitted in RecordForm.SaveAsync(zone, RecordForm.NewId, values, deps, req.Cancellation)
		from reply in Respond.Submitted(submitted, x => Views.Zone(x, Guard.UserName(req)))
		select reply;

	public static HandlerAsync EditRecord(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from record in req.Route<long>("record")
		from page in RecordForm.ViewAsync(zone, record, Parse.Query(req), deps, req.Cancellation)
		from reply in Reply.Html(Views.Zone(page, Guard.UserName(req)))
		select reply;

	public static HandlerAsync SaveRecord(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from record in req.Route<long>("record")
		from values in Parse.FormAsync(req)
		from submitted in RecordForm.SaveAsync(zone, record, values, deps, req.Cancellation)
		from reply in Respond.Submitted(submitted, x => Views.Zone(x, Guard.UserName(req)))
		select reply;

	public static HandlerAsync DeleteRecord(EditorDeps deps) => req =>
		from zone in req.Route<long>("zone")
		from record in req.Route<long>("record")
		from submitted in RecordForm.DeleteAsync(zone, record, deps)
		from reply in Respond.Submitted(submitted, x => Views.Zone(x, Guard.UserName(req)))
		select reply;

	public static HandlerAsync Providers(EditorDeps deps) => req =>
		from list in ProviderPages.ViewAsync(deps, req.Cancellation)
		from reply in Reply.Html(Views.Providers(list, Guard.UserName(req)))
		select reply;

	/// <summary>
	/// The query holds what has been typed so far, when the form is loaded again for another provider.
	/// </summary>
	public static Result<Reply> NewProvider(Req req) =>
		Reply.Html(Views.ProviderForm(ProviderPages.New(Parse.Query(req)), Guard.UserName(req)));

	public static HandlerAsync AddProvider(EditorDeps deps) => req =>
		from values in Parse.FormAsync(req)
		from submitted in ProviderPages.AddAsync(values, deps)
		from reply in Respond.Submitted(submitted, x => Views.ProviderForm(x, Guard.UserName(req)))
		select reply;

	public static HandlerAsync EditProvider(EditorDeps deps) => req =>
		from provider in req.Route<long>("provider")
		from form in ProviderPages.EditAsync(provider, Parse.Query(req), deps, req.Cancellation)
		from reply in Reply.Html(Views.ProviderForm(form, Guard.UserName(req)))
		select reply;

	public static HandlerAsync SaveProvider(EditorDeps deps) => req =>
		from provider in req.Route<long>("provider")
		from values in Parse.FormAsync(req)
		from submitted in ProviderPages.SaveAsync(provider, values, deps, req.Cancellation)
		from reply in Respond.Submitted(submitted, x => Views.ProviderForm(x, Guard.UserName(req)))
		select reply;

	public static HandlerAsync ProviderDeletion(EditorDeps deps) => req =>
		from provider in req.Route<long>("provider")
		from form in ProviderPages.DeletionAsync(provider, deps, req.Cancellation)
		from reply in Reply.Html(Views.ProviderForm(form, Guard.UserName(req)))
		select reply;

	public static HandlerAsync DeleteProvider(EditorDeps deps) => req =>
		from provider in req.Route<long>("provider")
		from values in Parse.FormAsync(req)
		from submitted in ProviderPages.DeleteAsync(provider, values, deps, req.Cancellation)
		from reply in Respond.Submitted(submitted, x => Views.ProviderForm(x, Guard.UserName(req)))
		select reply;
}

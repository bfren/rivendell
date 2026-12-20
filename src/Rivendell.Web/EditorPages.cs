// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.App;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Web;

/// <summary>
/// Adapter handlers for the zone, record and provider pages. The address that shows a form is also where it is sent, so
/// reloading the page after a form was refused shows the form again.
/// </summary>
internal static class EditorPages
{
	public static async Task<IResult> Zones(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(await ZoneList.ViewAsync(deps, ctx.RequestAborted), Slices.Zones.Create);

	public static async Task<IResult> NewZone(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(await ZoneForms.NewAsync(deps, ctx.RequestAborted), Slices.Form.Create);

	public static async Task<IResult> AddZone(HttpContext ctx, EditorDeps deps) =>
		Respond.Submitted(
			await Parse.FormAsync(ctx).BindAsync(form => ZoneForms.AddAsync(form, deps, ctx.RequestAborted)),
			Slices.Form.Create);

	public static async Task<IResult> ImportZone(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(await ImportForm.ViewAsync(deps, ctx.RequestAborted), Slices.Import.Create);

	public static async Task<IResult> SendImport(HttpContext ctx, EditorDeps deps) =>
		Respond.Submitted(
			await Parse.FormAsync(ctx).BindAsync(form => ImportForm.SendAsync(form, deps, ctx.RequestAborted)),
			Slices.Import.Create);

	public static async Task<IResult> Zone(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(await WithZone(ctx, id => ZonePages.ViewAsync(id, deps, ctx.RequestAborted)), Slices.Zone.Create);

	public static async Task<IResult> ZoneFile(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(
			await WithZone(ctx, id => ZonePages.FileAsync(id, deps, ctx.RequestAborted)), Slices.ZoneText.Create);

	public static async Task<IResult> CheckZone(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(
			await WithZone(ctx, id => ZonePages.CheckAsync(id, deps, ctx.RequestAborted)), Slices.ZoneText.Create);

	public static async Task<IResult> History(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(
			await WithZone(ctx, id => HistoryPages.ViewAsync(id, deps, ctx.RequestAborted)), Slices.History.Create);

	public static async Task<IResult> Snapshot(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(
			await WithSnapshot(ctx, (zone, id) => HistoryPages.FileAsync(zone, id, deps, ctx.RequestAborted)),
			Slices.ZoneText.Create);

	public static async Task<IResult> Restoration(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(
			await WithSnapshot(ctx, (zone, id) => HistoryPages.RestorationAsync(zone, id, deps, ctx.RequestAborted)),
			Slices.Form.Create);

	public static async Task<IResult> RestoreSnapshot(HttpContext ctx, EditorDeps deps) =>
		Respond.Submitted(
			await WithSnapshot(ctx, (zone, id) => HistoryPages.RestoreAsync(zone, id, deps, ctx.RequestAborted)),
			Slices.Form.Create);

	public static async Task<IResult> Settings(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(
			await WithZone(ctx, id => ZoneForms.SettingsAsync(id, deps, ctx.RequestAborted)), Slices.Form.Create);

	public static async Task<IResult> SaveSettings(HttpContext ctx, EditorDeps deps) =>
		Respond.Submitted(
			await WithZone(ctx, id => Parse.FormAsync(ctx)
				.BindAsync(form => ZoneForms.SaveSettingsAsync(id, form, deps, ctx.RequestAborted))),
			Slices.Form.Create);

	public static async Task<IResult> Removal(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(
			await WithZone(ctx, id => ZoneForms.RemovalAsync(id, deps, ctx.RequestAborted)), Slices.Form.Create);

	public static async Task<IResult> RemoveZone(HttpContext ctx, EditorDeps deps) =>
		Respond.Submitted(
			await WithZone(ctx, id => Parse.FormAsync(ctx)
				.BindAsync(form => ZoneForms.RemoveAsync(id, form, deps, ctx.RequestAborted))),
			Slices.Form.Create);

	/// <summary>
	/// The query holds what has been typed so far, when the form is loaded again for another type.
	/// </summary>
	public static async Task<IResult> NewRecord(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(
			await WithZone(ctx, id => RecordForm.ViewAsync(
				id, RecordForm.NewId, Parse.Query(ctx), deps, ctx.RequestAborted)),
			Slices.Zone.Create);

	public static async Task<IResult> AddRecord(HttpContext ctx, EditorDeps deps) =>
		Respond.Submitted(
			await WithZone(ctx, id => Parse.FormAsync(ctx)
				.BindAsync(form => RecordForm.SaveAsync(id, RecordForm.NewId, form, deps, ctx.RequestAborted))),
			Slices.Zone.Create);

	public static async Task<IResult> EditRecord(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(
			await WithRecord(ctx, (zone, record) => RecordForm.ViewAsync(
				zone, record, Parse.Query(ctx), deps, ctx.RequestAborted)),
			Slices.Zone.Create);

	public static async Task<IResult> SaveRecord(HttpContext ctx, EditorDeps deps) =>
		Respond.Submitted(
			await WithRecord(ctx, (zone, record) => Parse.FormAsync(ctx)
				.BindAsync(form => RecordForm.SaveAsync(zone, record, form, deps, ctx.RequestAborted))),
			Slices.Zone.Create);

	public static async Task<IResult> DeleteRecord(HttpContext ctx, EditorDeps deps) =>
		Respond.Submitted(
			await WithRecord(ctx, (zone, record) => RecordForm.DeleteAsync(zone, record, deps)),
			Slices.Zone.Create);

	public static async Task<IResult> Providers(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(await ProviderPages.ViewAsync(deps, ctx.RequestAborted), Slices.Providers.Create);

	public static Task<IResult> NewProvider() =>
		Task.FromResult<IResult>(Slices.Form.Create(ProviderPages.New()));

	public static async Task<IResult> AddProvider(HttpContext ctx, EditorDeps deps) =>
		Respond.Submitted(
			await Parse.FormAsync(ctx).BindAsync(form => ProviderPages.AddAsync(form, deps)), Slices.Form.Create);

	public static async Task<IResult> EditProvider(HttpContext ctx, EditorDeps deps) =>
		Respond.Page(
			await Parse.Id(ctx, "provider").BindAsync(id => ProviderPages.EditAsync(id, deps, ctx.RequestAborted)),
			Slices.Form.Create);

	public static async Task<IResult> SaveProvider(HttpContext ctx, EditorDeps deps) =>
		Respond.Submitted(
			await Parse.Id(ctx, "provider").BindAsync(id => Parse.FormAsync(ctx)
				.BindAsync(form => ProviderPages.SaveAsync(id, form, deps, ctx.RequestAborted))),
			Slices.Form.Create);

	private static Task<Result<T>> WithZone<T>(HttpContext ctx, Func<long, Task<Result<T>>> f) =>
		Parse.Id(ctx, "zone").BindAsync(f);

	private static Task<Result<T>> WithRecord<T>(HttpContext ctx, Func<long, long, Task<Result<T>>> f) =>
		WithZone(ctx, zone => Parse.Id(ctx, "record").BindAsync(record => f(zone, record)));

	private static Task<Result<T>> WithSnapshot<T>(HttpContext ctx, Func<long, long, Task<Result<T>>> f) =>
		WithZone(ctx, zone => Parse.Id(ctx, "snapshot").BindAsync(snapshot => f(zone, snapshot)));
}

// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.App;

namespace Rivendell.Web;

/// <summary>
/// One route: method, pattern, name and handler.
/// </summary>
/// <remarks>
/// Handlers are <see cref="RequestDelegate"/>s, so ASP.NET's parameter binding (and its
/// Request Delegate Generator / reflection) is never involved: parsing is explicit (<see cref="Parse"/>).
/// </remarks>
internal sealed record Route(string Method, string Pattern, string Name, RequestDelegate Handle);

/// <summary>
/// The route table, as data — mirrors Merlin's <c>Map(template, name).Get(...)</c> so the v2 port is mechanical.
/// </summary>
internal static class Routes
{
	public static ImmutableArray<Route> All(Composition c) =>
	[
		Get(Links.Zones, "zones", ctx => EditorPages.Zones(ctx, c.EditorDeps)),
		Get(Links.NewZone, "zone-new", ctx => EditorPages.NewZone(ctx, c.EditorDeps)),
		Post(Links.NewZone, "zone-add", ctx => EditorPages.AddZone(ctx, c.EditorDeps)),
		Get(Links.ImportZone, "zone-import", ctx => EditorPages.ImportZone(ctx, c.EditorDeps)),
		Post(Links.ImportZone, "zone-import-send", ctx => EditorPages.SendImport(ctx, c.EditorDeps)),
		Get("/zones/{zone}", "zone", ctx => EditorPages.Zone(ctx, c.EditorDeps)),
		Get("/zones/{zone}/file", "zone-file", ctx => EditorPages.ZoneFile(ctx, c.EditorDeps)),
		Get("/zones/{zone}/check", "zone-check", ctx => EditorPages.CheckZone(ctx, c.EditorDeps)),
		Get("/zones/{zone}/history", "zone-history", ctx => EditorPages.History(ctx, c.EditorDeps)),
		Get("/zones/{zone}/history/{snapshot}", "snapshot", ctx => EditorPages.Snapshot(ctx, c.EditorDeps)),
		Get(
			"/zones/{zone}/history/{snapshot}/restore",
			"snapshot-restoration",
			ctx => EditorPages.Restoration(ctx, c.EditorDeps)),
		Post(
			"/zones/{zone}/history/{snapshot}/restore",
			"snapshot-restore",
			ctx => EditorPages.RestoreSnapshot(ctx, c.EditorDeps)),
		Get("/zones/{zone}/settings", "zone-settings", ctx => EditorPages.Settings(ctx, c.EditorDeps)),
		Post("/zones/{zone}/settings", "zone-settings-save", ctx => EditorPages.SaveSettings(ctx, c.EditorDeps)),
		Get("/zones/{zone}/remove", "zone-removal", ctx => EditorPages.Removal(ctx, c.EditorDeps)),
		Post("/zones/{zone}/remove", "zone-remove", ctx => EditorPages.RemoveZone(ctx, c.EditorDeps)),
		Get("/zones/{zone}/records/new", "record-new", ctx => EditorPages.NewRecord(ctx, c.EditorDeps)),
		Post("/zones/{zone}/records/new", "record-add", ctx => EditorPages.AddRecord(ctx, c.EditorDeps)),
		Get("/zones/{zone}/records/{record}", "record", ctx => EditorPages.EditRecord(ctx, c.EditorDeps)),
		Post("/zones/{zone}/records/{record}", "record-save", ctx => EditorPages.SaveRecord(ctx, c.EditorDeps)),
		Post(
			"/zones/{zone}/records/{record}/delete",
			"record-delete",
			ctx => EditorPages.DeleteRecord(ctx, c.EditorDeps)),
		Get(Links.Providers, "providers", ctx => EditorPages.Providers(ctx, c.EditorDeps)),
		Get(Links.NewProvider, "provider-new", _ => EditorPages.NewProvider()),
		Post(Links.NewProvider, "provider-add", ctx => EditorPages.AddProvider(ctx, c.EditorDeps)),
		Get("/providers/{provider}", "provider", ctx => EditorPages.EditProvider(ctx, c.EditorDeps)),
		Post("/providers/{provider}", "provider-save", ctx => EditorPages.SaveProvider(ctx, c.EditorDeps)),
		Get(Links.Status, "status", ctx => Pages.Status(ctx, c.StatusDeps)),
		Get("/aot", "aot", ctx => Pages.AotText(ctx, c.StatusDeps)),
		Get("/serial/next", "serial-next", Pages.NextSerial),
		Get(Guard.HealthPath, "health", _ => Task.FromResult(Results.Text("ok"))),
	];

	public static void Map(WebApplication app, IEnumerable<Route> routes)
	{
		foreach (var route in routes)
		{
			app.MapMethods(route.Pattern, [route.Method], route.Handle).WithName(route.Name);
		}
	}

	private static Route Get(string pattern, string name, Func<HttpContext, Task<IResult>> handler) =>
		new("GET", pattern, name, async ctx => await (await handler(ctx)).ExecuteAsync(ctx));

	private static Route Post(string pattern, string name, Func<HttpContext, Task<IResult>> handler) =>
		Get(pattern, name, handler) with { Method = "POST" };
}

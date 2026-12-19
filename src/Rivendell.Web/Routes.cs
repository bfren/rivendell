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
		Get("/", "status", ctx => Pages.Status(ctx, c.StatusDeps)),
		Get("/aot", "aot", ctx => Pages.AotText(ctx, c.StatusDeps)),
		Get("/serial/next", "serial-next", Pages.NextSerial),
		Get("/healthz", "health", _ => Task.FromResult(Results.Text("ok"))),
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
}

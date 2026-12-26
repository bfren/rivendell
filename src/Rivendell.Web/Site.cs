// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin.Domain;
using Microsoft.AspNetCore.Http.Features;
using Rivendell.App;

namespace Rivendell.Web;

/// <summary>
/// Sets up the web app. Apart from <c>Program</c>, so that tests can run the real one.
/// </summary>
internal static class Site
{
	public static void Configure(Merlin.App app, Composition composition)
	{
		var services = app.Builder.Services;

		// an import sends a value for each record that is ticked, and the default is 1024 (#227). Kestrel's limit on
		// the size of a request is enough
		services.Configure<FormOptions>(x => x.ValueCountLimit = int.MaxValue);
		services.AddSingleton(composition.EditorDeps);
		services.AddSingleton(composition.StatusDeps);
		services.AddSingleton(composition.BackupsDeps);
		services.AddHostedService(x => new PublisherService(
			composition.Publisher,
			x.GetRequiredService<ILogger<PublisherService>>()));
		services.AddHostedService(x => new CheckerService(
			composition.Checker,
			x.GetRequiredService<ILogger<CheckerService>>()));
		services.AddHostedService(x => new SystemCheckerService(
			composition.SystemChecker,
			x.GetRequiredService<ILogger<SystemCheckerService>>()));
		services.AddHostedService(x => new StatusLogService(
			composition.StatusLog,
			x.GetRequiredService<ILogger<StatusLogService>>()));
		services.AddHostedService(x => new DdnsService(
			composition.DdnsDeps,
			x.GetRequiredService<ILogger<DdnsService>>()));
		services.AddHostedService(x => new HeartbeatService(
			composition.HeartbeatDeps,
			x.GetRequiredService<ILogger<HeartbeatService>>()));
		services.AddHostedService(x => new AlerterService(
			composition.Alerter,
			x.GetRequiredService<ILogger<AlerterService>>()));

		// no reply can be shown in a frame, where one click the user can't see could save a form that the address
		// filled in. It is middleware and comes first, to cover what Guard refuses and static files, as hooks can't (#149)
		//
		// Nothing is loaded or run but our own files, so text that got into a page as HTML can't bring a script or a
		// style with it. The hashes are the two styles that can't be in site.css: the page for no user, which Guard
		// lets load no file (#66), and the icon, which is a file of its own. data: is for the icons in Tabler's
		// styles and that page's empty icon. A view can't have a script or a style of its own, nor an on… or style
		// attribute: use site.js and site.css (#161)
		app.Use(b => b.Use(next => ctx =>
		{
			ctx.Response.Headers.XFrameOptions = "DENY";
			ctx.Response.Headers.ContentSecurityPolicy =
				"default-src 'self'; " +
				"style-src 'self' 'sha256-joSEFQxNP/YPSHBwvdMoFOBn6oBismxd5Q/8qkYRXo0=' " +
				"'sha256-iU4bNp1DjFd1Q7xtx9z2yglhjgJxfviOx3kGRn/QvUs='; " +
				"img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'";
			return next(ctx);
		}));

		var access = Config.ReadAccess(app.Builder.Configuration, app.Builder.Environment);
		app.Use(b => b.Use(next => ctx => Guard.RunAsync(ctx, next, access)));
		app.Use(b => b.UseStaticFiles());

		// on the router, so a new route can't be left out. ErrorPages is for what isn't a failure: an address that
		// doesn't exist, and an exception. Csrf needs no token, because the browser says which site sent a form. It
		// never refuses a GET, so a GET must not change anything
		app.Router
			.Use(Respond.ErrorPages())
			.Use(Respond.Failures())
			.Use(Hook.Csrf());
		Routes.Map(app.Router);
	}
}

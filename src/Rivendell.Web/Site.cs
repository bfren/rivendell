// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin.Domain;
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
		services.AddSingleton(composition.EditorDeps);
		services.AddSingleton(composition.StatusDeps);
		services.AddHostedService(x => new PublisherService(
			composition.Publisher,
			x.GetRequiredService<ILogger<PublisherService>>()));
		services.AddHostedService(x => new CheckerService(
			composition.Checker,
			x.GetRequiredService<ILogger<CheckerService>>()));
		services.AddHostedService(x => new SystemCheckerService(
			composition.SystemChecker,
			x.GetRequiredService<ILogger<SystemCheckerService>>()));
		services.AddHostedService(x => new DdnsService(
			composition.DdnsDeps,
			x.GetRequiredService<ILogger<DdnsService>>()));
		services.AddHostedService(x => new AlerterService(
			composition.Alerter,
			x.GetRequiredService<ILogger<AlerterService>>()));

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

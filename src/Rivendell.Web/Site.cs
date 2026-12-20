// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Microsoft.AspNetCore.DataProtection;
using Rivendell.App;

namespace Rivendell.Web;

/// <summary>
/// Builds the web app. Apart from <c>Program</c>, so that tests can run the real one.
/// </summary>
internal static class Site
{
	public static WebApplication Build(WebApplicationBuilder builder, Composition composition)
	{
		// kept beside the database, so that a restart doesn't make every open page out of date
		builder.Services.AddDataProtection().PersistKeysToFileSystem(Config.ReadKeys(builder.Configuration));
		builder.Services.AddAntiforgery();
		builder.Services.AddHostedService(services => new PublisherService(
			composition.Publisher,
			services.GetRequiredService<ILogger<PublisherService>>()));
		builder.Services.AddHostedService(services => new CheckerService(
			composition.Checker,
			services.GetRequiredService<ILogger<CheckerService>>()));
		builder.Services.AddHostedService(services => new DdnsService(
			composition.DdnsDeps,
			services.GetRequiredService<ILogger<DdnsService>>()));

		var access = Config.ReadAccess(builder.Configuration, builder.Environment);
		var app = builder.Build();
		app.Use(next => ctx => Guard.RunAsync(ctx, next, access));
		app.UseStaticFiles(); // before the cookie, which would stop browsers from caching them
		app.Use(next => ctx => Guard.SetCookieAsync(ctx, next));
		Routes.Map(app, Routes.All(composition));
		return app;
	}
}

// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.App;
using Rivendell.Data;
using Rivendell.Web;

Db.Init();

var builder = WebApplication.CreateSlimBuilder(args);
var settings = Config.ReadSettings(builder.Configuration);
var composition = new Composition(settings);
builder.Services.AddHostedService(services => new PublisherService(
	composition.Publisher,
	services.GetRequiredService<ILogger<PublisherService>>()));

var app = builder.Build();

(await Migrator.MigrateAsync(settings.ConnectionString, app.Lifetime.ApplicationStopping))
	.Expect("The database could not be brought up to date");

app.UseStaticFiles();
Routes.Map(app, Routes.All(composition));

app.Run();

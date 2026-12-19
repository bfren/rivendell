// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.App;
using Rivendell.Data;
using Rivendell.Web;

Db.Init();

var builder = WebApplication.CreateSlimBuilder(args);
var app = builder.Build();

var settings = Config.ReadSettings(app.Configuration);
(await Migrator.MigrateAsync(settings.ConnectionString, app.Lifetime.ApplicationStopping))
	.Expect("The database could not be brought up to date");

var composition = new Composition(settings);

app.UseStaticFiles();
Routes.Map(app, Routes.All(composition));

app.Run();

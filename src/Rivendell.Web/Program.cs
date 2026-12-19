// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Data;
using Rivendell.Web;

Db.Init();

var builder = WebApplication.CreateSlimBuilder(args);
var settings = Config.ReadSettings(builder.Configuration);
var app = Site.Build(builder, new(settings));

(await Migrator.MigrateAsync(settings.ConnectionString, app.Lifetime.ApplicationStopping))
	.Expect("The database could not be brought up to date");

app.Run();

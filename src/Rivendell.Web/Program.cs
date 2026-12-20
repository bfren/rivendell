// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin;
using Rivendell.Data;
using Rivendell.Web;

Db.Init();

var app = new App(args);
var settings = Config.ReadSettings(app.Builder.Configuration);
Site.Configure(app, new(settings));

(await Migrator.MigrateAsync(settings.ConnectionString, CancellationToken.None))
	.Expect("The database could not be brought up to date");

await app.RunAsync();

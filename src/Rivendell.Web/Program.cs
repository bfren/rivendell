// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.App;
using Rivendell.Data;
using Rivendell.Web;

Db.Init();

var builder = WebApplication.CreateSlimBuilder(args);
var app = builder.Build();

var composition = new Composition(Config.ReadSettings(app.Configuration));

app.UseStaticFiles();
Routes.Map(app, Routes.All(composition));

app.Run();

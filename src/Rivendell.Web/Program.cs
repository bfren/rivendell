// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin;
using Rivendell.App;
using Rivendell.Bind;
using Rivendell.Data;
using Rivendell.Domain;
using Rivendell.Web;
using Wrap;
using Wrap.Extensions;

Db.Init();

var app = new App(args);
var settings = Config.ReadSettings(app.Builder.Configuration);
Site.Configure(app, new(settings));

Db.Protect(settings.ConnectionString)
	.Expect("The database could not be kept from other users");
(await Migrator.MigrateAsync(settings.ConnectionString, CancellationToken.None))
	.Expect("The database could not be brought up to date");

// BIND doesn't start without it, and waits for the app (#76)
TransferLogFile.CreateFolder(new BindPaths(settings.BindDirectory))
	.Expect("The folder for BIND's log could not be made");

// a key that is missing stops only the zones that use it, and their pages say so, so the app can still start
(await KeyImport.RunAsync(settings, LogKeyFailure, CancellationToken.None)).InspectFailure(LogKeyFailure);

await app.RunAsync();

void LogKeyFailure(Failure failure) =>
	Console.Error.WriteLine($"A key in {settings.KeysDirectory} could not be read: {failure}");

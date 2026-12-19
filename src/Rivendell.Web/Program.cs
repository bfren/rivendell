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

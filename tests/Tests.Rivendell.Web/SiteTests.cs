// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Rivendell.Data;
using Rivendell.Domain;

namespace Rivendell.Web.Tests;

/// <summary>
/// The real app, with a real database in a temporary folder, over HTTP.
/// </summary>
public sealed class SiteTests : IAsyncLifetime
{
	// nothing answers there, and the real one must not be asked
	private static readonly Uri NoRelay =
		new("http://127.0.0.1:1");

	private readonly DirectoryInfo folder =
		Directory.CreateTempSubdirectory("rivendell-tests-");

	private readonly List<WebApplication> apps =
		[];

	private static CancellationToken Ct =>
		TestContext.Current.CancellationToken;

	private string Database =>
		Path.Combine(folder.FullName, "test.db");

	public ValueTask InitializeAsync()
	{
		Db.Init();
		return ValueTask.CompletedTask;
	}

	public async ValueTask DisposeAsync()
	{
		foreach (var app in apps)
		{
			await app.StopAsync(CancellationToken.None); // waits for the publisher, which may have the database open
			await app.DisposeAsync();
		}

		Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
		folder.Delete(recursive: true);
	}

	[Fact]
	public async Task Nothing_But_The_Health_Check_Answers_Without_The_Proxys_Header()
	{
		// Arrange
		using var client = await StartAsync(user: "");
		var routes = Routes.All(new(new(Database, folder.FullName, new(IPAddress.Loopback, 5353), NoRelay)));

		// Act
		var answered = new List<string>();
		foreach (var path in routes.Select(x => Fill(x.Pattern)).Append("/lib/htmx/htmx.min.js").Append("/nowhere"))
		{
			using var get = await client.GetAsync(path, Ct);
			using var post = await client.PostAsync(path, null, Ct);
			if (get.StatusCode != HttpStatusCode.Unauthorized || post.StatusCode != HttpStatusCode.Unauthorized)
			{
				answered.Add(path);
			}
		}

		// Assert
		Assert.Equal(["/healthz"], answered);
	}

	[Fact]
	public async Task No_Change_Is_Accepted_Without_The_Token()
	{
		// Arrange: a cookie but no token, which is what another site could make a browser send
		using var client = await StartAsync();
		await client.GetStringAsync("/", Ct);
		var posts = Routes.All(new(new(Database, folder.FullName, new(IPAddress.Loopback, 5353), NoRelay)))
			.Where(x => x.Method != "GET")
			.ToList();

		// Act
		var statuses = new List<HttpStatusCode>();
		foreach (var route in posts)
		{
			using var response = await client.PostAsync(Fill(route.Pattern), Hetzner(), Ct);
			statuses.Add(response.StatusCode);
		}

		// Assert
		Assert.NotEmpty(posts);
		Assert.All(statuses, x => Assert.Equal(HttpStatusCode.Forbidden, x));
		Assert.DoesNotContain("Hetzner", await client.GetStringAsync("/providers", Ct));
	}

	[Fact]
	public async Task A_Form_Is_Saved_With_The_Token_From_The_Page_And_Its_Text_Is_Encoded()
	{
		// Arrange
		using var client = await StartAsync();
		await AddTokenAsync(client);

		// Act
		using var marked = await client.PostAsync(
			"/providers/new", Form(("name", "<b>\"x\"</b>"), ("tsig-key", "x-xfr")), Ct);
		using var refused = await client.PostAsync("/providers/new", Form(("nameservers", "</textarea><b>")), Ct);
		using var saved = await client.PostAsync("/providers/new", Hetzner(), Ct);

		// Assert
		Assert.Equal(HttpStatusCode.OK, marked.StatusCode); // valid: the name can be anything
		Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
		Assert.DoesNotContain("<b>", await refused.Content.ReadAsStringAsync(Ct));
		Assert.Equal("/providers", saved.RequestMessage?.RequestUri?.AbsolutePath);
		var list = await saved.Content.ReadAsStringAsync(Ct);
		Assert.Contains("ns1.first-ns.de", list);
		Assert.Contains("&lt;b&gt;", list);
		Assert.DoesNotContain("<b>", list);
	}

	[Fact]
	public async Task A_Form_That_Can_Not_Be_Read_Is_A_Bad_Request()
	{
		// Arrange
		using var client = await StartAsync();
		await AddTokenAsync(client);
		using var broken = new StringContent("--x\r\nno end");
		broken.Headers.ContentType = new("multipart/form-data") { Parameters = { new("boundary", "x") } };

		// Act
		using var response = await client.PostAsync("/providers/new", broken, Ct);

		// Assert
		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
	}

	[Fact]
	public async Task A_Token_Still_Works_After_A_Restart()
	{
		// Arrange
		var cookies = new CookieContainer();
		using var before = await StartAsync(cookies: cookies);
		var token = await AddTokenAsync(before);

		// Act: cookies don't depend on the port
		using var after = await StartAsync(cookies: cookies);
		after.DefaultRequestHeaders.Add("RequestVerificationToken", token);
		using var response = await after.PostAsync("/providers/new", Hetzner(), Ct);

		// Assert
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
	}

	[Theory]
	[InlineData("Development", HttpStatusCode.OK)]
	[InlineData("Production", HttpStatusCode.Unauthorized)]
	public async Task The_Stand_In_User_Works_Only_In_Development(string environment, HttpStatusCode expected)
	{
		// Arrange
		using var client = await StartAsync(user: "", environment: environment, standIn: "ben");

		// Act
		using var response = await client.GetAsync("/", Ct);

		// Assert
		Assert.Equal(expected, response.StatusCode);
	}

	[Fact]
	public async Task Every_Page_About_A_Zone_Can_Be_Shown()
	{
		// Arrange
		using var client = await StartAsync();
		var zone = await SaveZoneAsync();
		string[] pages =
		[
			"/", "/zones/new", "/zones/import",
			$"/zones/{zone.Id}", $"/zones/{zone.Id}/file", $"/zones/{zone.Id}/settings",
			$"/zones/{zone.Id}/history", $"/zones/{zone.Id}/history/1", $"/zones/{zone.Id}/history/1/restore",
			$"/zones/{zone.Id}/remove", $"/zones/{zone.Id}/records/new", $"/zones/{zone.Id}/records/new?type=SRV",
			$"/zones/{zone.Id}/records/{zone.Records[0].Id}", "/providers", "/providers/new",
			$"/providers/{zone.Providers[0].Id}", "/status",
		];

		// Act
		var shown = new Dictionary<string, string>();
		foreach (var page in pages)
		{
			shown[page] = await client.GetStringAsync(page, Ct);
		}

		// Assert: the form for a type has its fields and holds what was saved
		Assert.All(shown.Values, x => Assert.Contains("id=\"main\"", x));
		Assert.Contains("name=\"port\"", shown[$"/zones/{zone.Id}/records/new?type=SRV"]);
		Assert.Contains("value=\"192.0.2.1\"", shown[$"/zones/{zone.Id}/records/{zone.Records[0].Id}"]);
		Assert.Contains($"href=\"/zones/{zone.Id}/history/1/restore\"", shown[$"/zones/{zone.Id}/history"]);
		Assert.Contains("the old file", shown[$"/zones/{zone.Id}/history/1"]);
		Assert.Contains("BIND not told yet", shown["/"]);
		Assert.Contains("BIND has not been told yet", shown[$"/zones/{zone.Id}"]);
		Assert.Contains("Hetzner ?", shown["/"]);
		Assert.Contains("Not checked yet", shown[$"/zones/{zone.Id}"]);
	}

	[Theory]
	[InlineData("/zones/1")]
	[InlineData("/zones/x")]
	[InlineData("/zones/1/records/1")]
	[InlineData("/zones/1/history")]
	[InlineData("/zones/1/history/1")]
	[InlineData("/providers/1")]
	public async Task A_Page_About_Something_That_Does_Not_Exist_Is_Not_Found(string path)
	{
		// Arrange
		using var client = await StartAsync();

		// Act
		using var response = await client.GetAsync(path, Ct);

		// Assert
		Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
	}

	private async Task<HttpClient> StartAsync(
		string user = "ben",
		string environment = "Production",
		string standIn = "",
		CookieContainer? cookies = null)
	{
		var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
		{
			EnvironmentName = environment,
			ContentRootPath = folder.FullName,
		});
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Logging.ClearProviders();
		builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
		{
			["Rivendell:Database"] = Database,
			["Rivendell:BindDirectory"] = folder.FullName,
			["Rivendell:DevUser"] = standIn,
			["Rivendell:Relay"] = NoRelay.ToString(),
		});

		var settings = Config.ReadSettings(builder.Configuration);
		(await Migrator.MigrateAsync(settings.ConnectionString, Ct)).AssertOk();
		var app = Site.Build(builder, new(settings));
		apps.Add(app);
		await app.StartAsync(Ct);

		var client = new HttpClient(new HttpClientHandler { CookieContainer = cookies ?? new() })
		{
			BaseAddress = new(app.Urls.Single()),
		};
		if (user.Length > 0)
		{
			client.DefaultRequestHeaders.Add("X-authentik-username", user);
		}

		return client;
	}

	// straight into the database, because publishing needs BIND's tools, with an earlier version in its history
	private async Task<Zone> SaveZoneAsync()
	{
		var name = DomainName.Parse("example.com").AssertOk();
		return (await Db.WriteAsync(
			$"Data Source={Database}",
			async tx =>
			{
				var provider = (await ProviderStore.SaveAsync(
					tx,
					new(0, "Hetzner", [DomainName.Parse("ns1.first-ns.de").AssertOk()], [], [], [], "test-xfr"),
					Ct)).AssertOk();
				(await PendingStore.MarkAsync(tx, name, Ct)).AssertOk();
				var zone = (await ZoneStore.SaveAsync(
					tx,
					new(
						0,
						name,
						2026121900,
						3600,
						new(name, 3600, 600, 2419200, 300),
						DnssecState.Off,
						[provider],
						[new(-1, OwnerName.Apex, 3600, new A(IPAddress.Parse("192.0.2.1")), M.None, M.None)]),
					DateTimeOffset.UnixEpoch,
					Ct)).AssertOk();
				(await SnapshotStore.AddAsync(
					tx,
					zone with { Serial = 2026121800 },
					"the old file",
					"edit",
					DateTimeOffset.UnixEpoch,
					Ct)).AssertOk();
				return R.Wrap(zone);
			},
			Ct)).AssertOk();
	}

	private static async Task<string> AddTokenAsync(HttpClient client)
	{
		var page = WebUtility.HtmlDecode(await client.GetStringAsync("/", Ct));
		var token = Regex.Match(page, "\"RequestVerificationToken\":\"([^\"]+)\"").Groups[1].Value;
		client.DefaultRequestHeaders.Add("RequestVerificationToken", token);
		return token;
	}

	private static string Fill(string pattern) =>
		Regex.Replace(pattern, @"\{\w+\}", "1");

	private static FormUrlEncodedContent Hetzner() =>
		Form(("name", "Hetzner"), ("nameservers", "ns1.first-ns.de"), ("tsig-key", "hetzner-xfr"));

	private static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
		new(fields.Select(x => KeyValuePair.Create(x.Key, x.Value)));
}

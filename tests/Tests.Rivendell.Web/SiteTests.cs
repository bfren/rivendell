// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Merlin.Replies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rivendell.App;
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

	private const string ProxySecret =
		"0123456789abcdef0123456789abcdef";

	private readonly DirectoryInfo folder =
		Directory.CreateTempSubdirectory("rivendell-tests-");

	private readonly List<Merlin.App.Running> apps =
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
			await app.DisposeAsync(); // waits for the publisher, which may have the database open
		}

		Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
		folder.Delete(recursive: true);
	}

	[Fact]
	public async Task Nothing_But_The_Health_Check_Answers_Without_The_Proxys_Header()
	{
		// Arrange
		using var client = await StartAsync(user: "");

		// Act
		var answered = new List<string>();
		// Guard is middleware ahead of everything else, so an address with no route shows it covers every route
		foreach (var path in new[] { "/", "/providers/new", "/lib/htmx/htmx.min.js", "/nowhere", "/healthz" })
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
	public async Task The_Backups_Page_Has_Each_Reason_And_A_Button_To_Copy_Each_Command()
	{
		// Arrange
		using var client = await StartAsync();

		// Act
		var none = await client.GetStringAsync("/backups", Ct);
		folder.CreateSubdirectory("backup/2026-12-26-2200");
		await File.WriteAllTextAsync(
			Path.Combine(folder.FullName, "backup", ".2026-12-26-2200.reason"), "manual", Ct);
		var one = await client.GetStringAsync("/backups", Ct);

		// Assert
		Assert.Contains("There are no backups yet", none);
		Assert.Contains("data-copy=\"./rv backup\"", none);
		Assert.Contains("Backups are kept for <strong>28 days</strong>", none);
		Assert.Contains("data-copy=\"./rv restore 2026-12-26-2200\"", one);
		Assert.Contains("data-copy=\"./rv delete 2026-12-26-2200\"", one);
		Assert.Matches("<abbr [^>]*title=\"Someone ran ./rv backup.\"[^>]*>manual</abbr>", one);
	}

	// Guard refuses every other file too, so a page that asked for one would look broken (#66)
	[Fact]
	public async Task The_Page_For_No_User_Says_What_To_Do_And_Needs_Nothing_Else()
	{
		// Arrange
		using var client = await StartAsync(user: "");

		// Act
		using var response = await client.GetAsync("/", Ct);

		// Assert
		var page = await response.Content.ReadAsStringAsync(Ct);
		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
		Assert.Contains("You're not logged in", page);
		Assert.Contains("aria-label=\"Rivendell\"", page);
		Assert.DoesNotContain("<nav", page);
		Assert.Equal(["href=\"data:,\""], Regex.Matches(page, "(?:href|src|url\\()[^ >]*").Select(x => x.Value));
	}

	// in a frame on another site, one click that the user can't see could save a form, which the address can fill in.
	// The health check has no user, a file and an address with no route have no handler, and the 403 is from Csrf (#149)
	// The same replies have the whole policy, which lets nothing but our own files load or run (#161)
	[Theory]
	[InlineData("ben", "/", HttpStatusCode.OK)]
	[InlineData("ben", "/site.css", HttpStatusCode.OK)]
	[InlineData("ben", "/nowhere", HttpStatusCode.NotFound)]
	[InlineData("ben", "/providers/new", HttpStatusCode.Forbidden)]
	[InlineData("", "/", HttpStatusCode.Unauthorized)]
	[InlineData("", "/healthz", HttpStatusCode.OK)]
	public async Task No_Reply_Can_Be_Shown_In_A_Frame(string user, string path, HttpStatusCode expected)
	{
		// Arrange
		using var client = await StartAsync(user);
		using var request = new HttpRequestMessage(
			expected == HttpStatusCode.Forbidden ? HttpMethod.Post : HttpMethod.Get, path);
		request.Headers.Add("Sec-Fetch-Site", "cross-site");

		// Act
		using var response = await client.SendAsync(request, Ct);

		// Assert
		Assert.Equal(expected, response.StatusCode);
		Assert.Equal(["DENY"], response.Headers.GetValues("X-Frame-Options"));
		Assert.Equal(
			[
				"default-src 'self'; " +
				"style-src 'self' 'sha256-joSEFQxNP/YPSHBwvdMoFOBn6oBismxd5Q/8qkYRXo0=' " +
				"'sha256-Vl8Lp8nxHRSZDv80lja4IirbB9oF0ZbpXTaKgROW5rw='; " +
				"img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'"
			],
			response.Headers.GetValues("Content-Security-Policy"));
	}

	// the policy allows these two styles by their hashes, so a change to either must change the policy with it, or the
	// page for no user loses its layout and the icon its colours (#161)
	[Theory]
	[InlineData("", "/")]
	[InlineData("ben", "/favicon.svg")]
	public async Task A_Style_That_Is_Not_In_A_File_Of_Styles_Is_Named_In_The_Policy(string user, string path)
	{
		// Arrange
		using var client = await StartAsync(user);

		// Act
		using var response = await client.GetAsync(path, Ct);

		// Assert
		var text = await response.Content.ReadAsStringAsync(Ct);
		var style = Regex.Match(text, "<style>(.*?)</style>", RegexOptions.Singleline).Groups[1].Value;
		var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(style)));
		Assert.NotEmpty(style);
		Assert.Contains($"'sha256-{hash}'", response.Headers.GetValues("Content-Security-Policy").Single());
	}

	// the policy stops these without a word outside the browser's console, so a view that gains one must fail here.
	// Views.cs is read too, because it writes attributes of its own. The one style is allowed by its hash (#161)
	[Fact]
	public void No_View_Has_A_Script_Or_A_Style_Of_Its_Own()
	{
		// Arrange
		var views = Directory.GetFiles(
			Path.Combine(AppContext.BaseDirectory, "Views"), "*", SearchOption.AllDirectories);
		var stopped = new Regex(
			@"<script\b(?![^>]*\ssrc=)|<style\b|\sstyle\s*=|\son[a-z]+\s*=|\bhx-on\b|javascript:",
			RegexOptions.IgnoreCase);

		// Act
		var found = views
			.SelectMany(x => stopped.Matches(File.ReadAllText(x))
				.Select(m => $"{Path.GetFileName(x)}: {m.Value.Trim()}"))
			.ToList();

		// Assert
		Assert.Contains(views, x => x.EndsWith("Layout.plume", StringComparison.Ordinal));
		Assert.Contains(views, x => Path.GetFileName(Path.GetDirectoryName(x)) != "Views");
		Assert.Contains(views, x => x.EndsWith("Views.cs", StringComparison.Ordinal));
		Assert.Equal(["NoUser.plume: <style"], found);
	}

	[Fact]
	public async Task Every_File_That_The_Layout_And_Its_Styles_Use_Is_Served()
	{
		// Arrange
		using var client = await StartAsync();
		var page = await client.GetStringAsync("/", Ct);
		var styles = await client.GetStringAsync("/site.css", Ct);
		var files = Regex.Matches(page, "(?:href|src)=\"(/[^\"]+\\.[a-z0-9]+)\"").Select(x => x.Groups[1].Value)
			.Concat(Regex.Matches(styles, "url\\(\"([^\"]+)\"\\)").Select(x => "/" + x.Groups[1].Value))
			.ToList();

		// Act
		var types = new Dictionary<string, string?>();
		foreach (var file in files)
		{
			using var response = await client.GetAsync(file, Ct);
			types[file] = response.IsSuccessStatusCode ? response.Content.Headers.ContentType?.MediaType : null;
		}

		// Assert
		Assert.Equal(
			new Dictionary<string, string?>
			{
				["/favicon.svg"] = "image/svg+xml",
				["/lib/htmx/htmx.min.js"] = "text/javascript",
				["/lib/inter/InterVariable.woff2"] = "font/woff2",
				["/lib/outfit/Outfit-SemiBold.woff2"] = "font/woff2",
				["/lib/tabler/tabler.min.css"] = "text/css",
				["/lib/tabler/tabler.min.js"] = "text/javascript",
				["/site.css"] = "text/css",
				["/site.js"] = "text/javascript",
			},
			types);
	}

	// a missing icon would only show as blank. Copy.plume is given its icon's name, as its last argument (#280)
	[Fact]
	public void The_Icon_File_Has_Only_The_Icons_In_Use()
	{
		// Arrange
		var views = Directory.GetFiles(
			Path.Combine(AppContext.BaseDirectory, "Views"), "*", SearchOption.AllDirectories);
		var webroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
		var icons = File.ReadAllText(Path.Combine(webroot, "lib", "bootstrap-icons", "bootstrap-icons.svg"));

		// Act
		var used = views.Append(Path.Combine(webroot, "site.js"))
			.SelectMany(x => Regex.Matches(
				File.ReadAllText(x), "bootstrap-icons\\.svg#([a-z0-9-]+)|\\{~ Copy\\(.*?, \"([a-z0-9-]+)\"\\) ~\\}"))
			.Select(x => x.Groups[1].Value + x.Groups[2].Value)
			.Distinct();

		// Assert
		Assert.Equal(used.Order(), Regex.Matches(icons, " id=\"([^\"]+)\"").Select(x => x.Groups[1].Value).Order());
	}

	// a browser draws the page without waiting for an image, so a logo in a file of its own flickers on every page (#95)
	[Fact]
	public async Task The_Logo_Is_In_The_Page()
	{
		// Arrange
		using var client = await StartAsync();

		// Act
		var page = await client.GetStringAsync("/", Ct);

		// Assert
		Assert.Matches("<a class=\"navbar-brand[^>]*>\\s*<svg [^>]*role=\"img\" aria-label=\"Rivendell\"", page);
		Assert.DoesNotContain("<img", page);
	}

	[Fact]
	public async Task The_Menu_Has_Backups_Before_Status()
	{
		// Arrange
		using var client = await StartAsync();

		// Act
		var page = await client.GetStringAsync("/", Ct);

		// Assert
		Assert.Matches(">Activity</a>\\s*<a [^>]*>Backups</a>\\s*<a [^>]*>Status</a>\\s*</nav>", page);
	}

	[Fact]
	public async Task The_Footer_Has_The_Version_Without_The_Commit()
	{
		// Arrange
		using var client = await StartAsync();
		var version = (await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Version"), Ct)).Trim();

		// Act
		var page = await client.GetStringAsync("/", Ct);

		// Assert
		Assert.Matches(
			"<footer[^>]*>\\s*<div[^>]*>copyright &copy; 2026-2027 <a href=\"https://github.com/bfren/rivendell\">bfren</a><br>"
			+ $"Rivendell {Regex.Escape(version)}</div>",
			page);
	}

	[Fact]
	public async Task No_Change_Is_Accepted_From_Another_Site()
	{
		// Arrange: what a browser sends when another site makes it send a form, as it adds the user by itself
		using var client = await StartAsync();
		client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");

		// Act
		using var saved = await client.PostAsync("/providers/new", Hetzner(), Ct);
		using var nowhere = await client.PostAsync("/nowhere", Hetzner(), Ct);

		// Assert: only the router's hooks run for an address with no route, so its 403 shows the check covers every
		// route. On a group, it would be a 404
		Assert.Equal(HttpStatusCode.Forbidden, saved.StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, nowhere.StatusCode);
		Assert.DoesNotContain("Hetzner", await client.GetStringAsync("/providers", Ct));
	}

	[Fact]
	public async Task A_Form_Is_Saved_From_Our_Own_Page_And_Its_Text_Is_Encoded()
	{
		// Arrange
		using var client = await StartAsync();
		client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");

		// Act
		using var marked = await client.PostAsync(
			"/providers/new", Form(("kind", "Other"), ("name", "<b>\"x\"</b>")), Ct);
		using var refused = await client.PostAsync("/providers/new", Form(("kind", "Other"), ("nameservers", "</textarea><b>")), Ct);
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
		using var broken = new StringContent("--x\r\nno end");
		broken.Headers.ContentType = new("multipart/form-data") { Parameters = { new("boundary", "x") } };

		// Act
		using var response = await client.PostAsync("/providers/new", broken, Ct);

		// Assert
		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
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

	// anything else that can reach the app can send a user name too, but not the proxy's secret (#150)
	[Theory]
	[InlineData("Production", ProxySecret, null)]
	[InlineData("Production", ProxySecret, "")]
	[InlineData("Production", ProxySecret, "0123456789abcdef0123456789abcde")]
	[InlineData("Production", ProxySecret, ProxySecret + "0")]
	[InlineData("Production", ProxySecret, "0123456789ABCDEF0123456789ABCDEF")]
	[InlineData("Development", "", null)]
	[InlineData("Development", "", "")] // no secret is set, so none is right, not even an empty one
	public async Task A_User_Name_Without_The_Proxys_Secret_Is_Not_Believed(
		string environment,
		string secret,
		string? sent)
	{
		// Arrange
		using var client = await StartAsync(environment: environment, secret: secret, sent: sent);

		// Act
		using var page = await client.GetAsync("/", Ct);
		using var health = await client.GetAsync("/healthz", Ct);

		// Assert
		Assert.Equal(HttpStatusCode.Unauthorized, page.StatusCode);
		Assert.Equal(HttpStatusCode.OK, health.StatusCode);
	}

	// an error has a menu too, and a refused form is shown by its own path through the code (#72)
	[Fact]
	public async Task The_Menu_Shows_Who_Is_Logged_In_With_The_Name_Encoded()
	{
		// Arrange
		using var client = await StartAsync(user: "<b>\"Ben\" & co</b>");
		client.DefaultRequestHeaders.Add("Accept", "text/html");

		// Act
		var page = await client.GetStringAsync("/", Ct);
		using var error = await client.GetAsync("/nowhere", Ct);
		using var refused = await client.PostAsync("/providers/new", Form(("kind", "Other"), ("nameservers", "?")), Ct);

		// Assert
		Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
		Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
		string[] pages = [page, await error.Content.ReadAsStringAsync(Ct), await refused.Content.ReadAsStringAsync(Ct)];
		Assert.All(pages, x => Assert.Equal("<b>\"Ben\" & co</b>", ShownUser(x)));
		Assert.All(pages, x => Assert.DoesNotContain("<b>", x));
	}

	[Theory]
	[InlineData("", "stand-in")]
	[InlineData("ben", "ben")]
	public async Task The_Menu_Shows_The_Stand_In_Only_When_The_Proxy_Sends_No_Name(string user, string expected)
	{
		// Arrange
		using var client = await StartAsync(user, "Development", "stand-in");

		// Act
		var page = await client.GetStringAsync("/", Ct);

		// Assert
		Assert.Equal(expected, ShownUser(page));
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
			$"/providers/{zone.Providers[0].Provider.Id}", "/status", "/providers/new?kind=Other",
			$"/zones/{zone.Id}/providers/{zone.Providers[0].Provider.Id}/key",
			$"/zones/{zone.Id}/history/1/changes/1", $"/zones/{zone.Id}/history/2/changes/1", "/activity",
			$"/zones/{zone.Id}/history/2/run",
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
		Assert.Contains($"href=\"/zones/{zone.Id}/history/2/run\">Show each</a>", shown[$"/zones/{zone.Id}/history"]);
		Assert.DoesNotContain("/history/1/restore", shown[$"/zones/{zone.Id}/history"]); // it is in the run (#269)
		Assert.Contains($"href=\"/zones/{zone.Id}/history/1/restore\"", shown[$"/zones/{zone.Id}/history/2/run"]);
		Assert.Contains(">History of example.com: 2 edits</h1>", shown[$"/zones/{zone.Id}/history/2/run"]);
		Assert.Matches( // it has to take the focus, or a keyboard or a tap couldn't open the tooltip (#289)
			"<abbr tabindex=\"0\" title=\"Changes made [^\"]+\" data-bs-toggle=\"tooltip\"[^>]+>2 edits</abbr>",
			shown[$"/zones/{zone.Id}/history"]);
		Assert.DoesNotContain("name=\"nameservers\"", shown["/providers/new"]);
		Assert.Contains("name=\"nameservers\"", shown["/providers/new?kind=Other"]);
		Assert.Contains("name=\"tsig-key\"", shown[$"/zones/{zone.Id}/providers/{zone.Providers[0].Provider.Id}/key"]);
		Assert.Matches("data-copy=\"a(\\+|&#43;|&#x2B;)b/c=\"", shown[$"/zones/{zone.Id}/settings"]);
		Assert.Contains("Set up at Hetzner", shown[$"/zones/{zone.Id}/settings"]);
		Assert.All(
			["/settings", "/history", "/file"],
			x => Assert.Contains(
				$"<a class=\"btn\" href=\"/zones/{zone.Id}\">Back</a>", shown[$"/zones/{zone.Id}{x}"]));
		Assert.Single(Regex.Matches(shown[$"/zones/{zone.Id}/settings"], ">Settings of example.com<"));
		Assert.Contains($"<a href=\"/zones/{zone.Id}\">example.com</a>", shown["/status"]);
		Assert.DoesNotContain("Set up at", shown[$"/zones/{zone.Id}"]); // it has a link to them instead (#94)
		var steps = Regex.Match(
			shown[$"/zones/{zone.Id}"],
			$"set up yet, see <a class=\"alert-link\" href=\"/zones/{zone.Id}/settings#([^\"]+)\"");
		Assert.True(steps.Success);
		Assert.Contains($"id=\"{steps.Groups[1].Value}\"", shown[$"/zones/{zone.Id}/settings"]);
		Assert.Contains("the old file", shown[$"/zones/{zone.Id}/history/1"]);
		Assert.Contains("Nothing differs but the serial", shown[$"/zones/{zone.Id}/history/1/changes/1"]);
		Assert.Contains("added: </span>the new file", shown[$"/zones/{zone.Id}/history/2/changes/1"]);
		Assert.Contains($"href=\"/zones/{zone.Id}/history/2/changes/1\"", shown[$"/zones/{zone.Id}/history/2/run"]);
		Assert.Contains($"href=\"/zones/{zone.Id}/history/1/changes/2\"", shown[$"/zones/{zone.Id}/history/1/restore"]);
		Assert.Contains("<h1 class=\"card-title\">Activity</h1>", shown["/activity"]);
		Assert.Contains("BIND not told yet", shown["/"]);
		Assert.Contains("BIND has not been told yet", shown[$"/zones/{zone.Id}"]);
		Assert.Contains("BIND has not been told yet", shown[$"/zones/{zone.Id}/settings"]); // saving goes there (#94)
		Assert.Contains("Hetzner ?", shown["/"]);
		Assert.Contains("Not checked yet", shown[$"/zones/{zone.Id}"]);
	}

	// nothing answers here: there is no relay and no BIND, which is when the page is needed
	[Fact]
	public async Task The_Status_Page_Shows_Every_Part_When_Nothing_Answers()
	{
		// Arrange
		using var client = await StartAsync();
		await SaveZoneAsync();

		// Act
		var page = await client.GetStringAsync("/status", Ct);

		// Assert
		string[] parts =
		[
			"Rivendell", "Remote&#x27;s version", "BIND", "Tunnel", "Home&#x27;s address", "Providers let in", "Zones",
		];
		Assert.Equal(parts, Regex.Matches(page, "<tr>\\s*<td[^>]*>([^<]+)</td>\\s*<td><span class=\"badge").Select(x => x.Groups[1].Value));
		Assert.Contains("BIND has not been told yet: <a href=\"/zones/1\">example.com</a>", page);
		Assert.Matches("<details class=\"card\">\\s*<summary[^>]*>\\s*<h2[^>]*>Technical details", page); // closed
	}

	[Fact]
	public void What_To_Run_On_The_Remote_Can_Be_Copied_From_The_Status_Page()
	{
		// Arrange
		var row = new StatusRow("Providers let in", new("!", "needs attention", ""), ["It is blocked."])
		{
			Steps = [new("Run this.", [new("Command", "./rv provider 192.0.2.1")])],
		};

		// Act
		var html = Assert.IsType<HtmlReply>(
			Reply.Html(Views.Status(new("Checked now", [row], [], new("", false, "", "")), "ben")).AssertOk()).Content!;

		// Assert
		Assert.Matches("(?s)It is blocked.*Run this.*data-copy=\"./rv provider 192.0.2.1\"", html);
	}

	// there is no topic here and no relay. A GET can come from another site, so it must not send anything
	[Fact]
	public async Task A_Test_Alert_Is_Sent_Only_By_A_Post_From_This_Site_And_The_Page_Says_What_Came_Of_It()
	{
		// Arrange
		using var client = await StartAsync();
		using var forged = new HttpRequestMessage(HttpMethod.Post, "/status/test-remote");
		forged.Headers.Add("Sec-Fetch-Site", "cross-site");

		// Act
		var before = await client.GetStringAsync("/status", Ct);
		using var get = await client.GetAsync("/status/test-remote", Ct);
		using var elsewhere = await client.SendAsync(forged, Ct);
		using var home = await client.PostAsync("/status/test-home", null, Ct);
		using var remote = await client.PostAsync("/status/test-remote", null, Ct);

		// Assert
		Assert.Contains("No alerts are set up at home", before);
		Assert.Equal(["/status/test-remote"], Regex.Matches(before, "hx-post=\"([^\"]+)\"").Select(x => x.Groups[1].Value));
		Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, elsewhere.StatusCode);
		Assert.Contains("No alerts are set up at home", await home.Content.ReadAsStringAsync(Ct));
		Assert.Contains("run ./rv alerts test there", await remote.Content.ReadAsStringAsync(Ct));
	}

	// The browser shows its own progress for a page that it loads itself. Only htmx asks before deleting, so without it
	// the form would delete at once (#68).
	[Fact]
	public async Task The_Browser_Loads_Each_Page_And_Htmx_Asks_Before_Deleting()
	{
		// Arrange
		using var client = await StartAsync();
		var zone = await SaveZoneAsync();

		// Act
		var page = await client.GetStringAsync($"/zones/{zone.Id}", Ct);

		// Assert
		Assert.DoesNotContain("hx-boost", page);
		Assert.Matches("<form[^>]+/delete\"[^>]+hx-post=[^>]+hx-confirm=\"Delete the A record at @", page);
	}

	// site.js finds these by name, and leaves the cookie or the dialog alone if one is missing (#81, #83)
	[Fact]
	public async Task The_Script_And_The_Page_Agree_On_What_It_Fills_In()
	{
		// Arrange
		using var client = await StartAsync();
		var zone = await SaveZoneAsync(text: "say \"<b>\" & go");

		// Act
		var page = await client.GetStringAsync($"/zones/{zone.Id}", Ct);
		var script = await client.GetStringAsync("/site.js", Ct);

		// Assert
		string[] ids = ["done", "busy", "failed", "confirm", "confirm-title", "confirm-detail", "confirm-yes"];
		Assert.All(ids, x => Assert.Contains($"id=\"{x}\"", page));
		Assert.All(ids, x => Assert.Contains($"\"{x}\"", script));
		Assert.Contains(Respond.DoneCookie + "=(", script);
		Assert.Contains("data-confirm-detail=\"192.0.2.1\"", page);
		Assert.DoesNotContain("<b>", page);
	}

	// a refused save keeps the address of the page that it was opened on, so reloading doesn't open the form (#75)
	[Fact]
	public async Task A_Refused_Save_Does_Not_Change_The_Address()
	{
		// Arrange
		using var client = await StartAsync();

		// Act
		var page = await client.GetStringAsync("/", Ct);

		// Assert
		Assert.Contains("hx-status:422:inherited=\"replace:false\"", page);
	}

	// htmx takes one element out of the whole page that it is sent, so both pages must have the same one (#75)
	[Fact]
	public async Task A_Record_And_Its_Form_Are_In_The_Same_Place()
	{
		// Arrange
		using var client = await StartAsync();
		var zone = await SaveZoneAsync();
		var record = $"/zones/{zone.Id}/records/{zone.Records[0].Id}";

		// Act
		var page = await client.GetStringAsync($"/zones/{zone.Id}", Ct);
		var editing = await client.GetStringAsync(record, Ct);
		var adding = await client.GetStringAsync($"/zones/{zone.Id}/records/new", Ct);

		// Assert
		var row = $"<tr id=\"record-{zone.Records[0].Id}\" hx-target:inherited=\"#record-{zone.Records[0].Id}\"";
		Assert.Contains(row, page);
		Assert.Contains(row, editing);
		Assert.Contains($"href=\"{record}\" hx-get=\"{record}\"", page);
		Assert.Matches($"hx-get=\"/zones/{zone.Id}\"[^>]* data-close", editing);
		Assert.Matches($"<form[^>]+hx-post=\"{record}\" hx-target=\"#main\"", editing);
		Assert.Contains("id=\"record-new\"", page);
		Assert.Contains("id=\"record-new\"", adding);
	}

	[Fact]
	public async Task Records_Have_A_Header_With_A_Body_Only_While_The_Form_Is_Open()
	{
		// Arrange
		using var client = await StartAsync();
		var zone = await SaveZoneAsync();

		// Act
		var closed = Card(await client.GetStringAsync($"/zones/{zone.Id}", Ct));
		var open = Card(await client.GetStringAsync($"/zones/{zone.Id}/records/new", Ct));

		// Assert
		Assert.Contains("<h2 class=\"card-title\">Records</h2>", closed);
		Assert.Matches("<a class=\"btn btn-primary\"[^>]*>Add a record</a>", closed);
		Assert.DoesNotContain("card-body", closed);
		Assert.Contains("<h2 class=\"card-title\">Records</h2>", open);
		Assert.DoesNotContain("data-open", open);
		Assert.Matches("class=\"card-body\">\\s*<form", open);

		static string Card(string page) =>
			Assert.Single(Regex.Matches(page, "<div[^>]* id=\"record-new\".*?(?=<div class=\"card mb-3\">)", RegexOptions.Singleline))
				.Value;
	}

	// site.js loads every record again if one has an error, which it finds by a red div, so the button must not be one.
	// The buttons have a class of their own and not text-danger, which would keep the text red under the pointer, where
	// the button itself goes red (#169)
	[Fact]
	public async Task Only_Delete_And_Remove_Are_Red_When_Nothing_Is_Wrong()
	{
		// Arrange
		using var client = await StartAsync();
		var zone = await SaveZoneAsync();

		// Act
		var page = await client.GetStringAsync($"/zones/{zone.Id}", Ct);
		var script = await client.GetStringAsync("/site.js", Ct);
		var styles = await client.GetStringAsync("/site.css", Ct);

		// Assert
		var red = Regex.Matches(page, "<(a|button|div) class=\"([^\"]*(?:text-danger|btn-red-on-hover))\"[^>]*>([^<]*)<")
			.Select(x => (x.Groups[1].Value, x.Groups[2].Value, x.Groups[3].Value))
			.Distinct();
		Assert.Equal(
			[("a", "btn btn-red-on-hover", "Remove"), ("button", "btn btn-sm btn-red-on-hover", "Delete")],
			red);
		Assert.Contains("querySelector(\"td div.text-danger\")", script);
		Assert.Matches(@"\.btn-red-on-hover \{[^}]*--tblr-btn-hover-bg: var\(--tblr-danger\);", styles);
	}

	// Tabler puts it as far from the top as from the side, which is below the middle of a box of one line. Its rule is
	// !important, so without that this one does nothing (#261)
	[Fact]
	public async Task The_X_In_A_Textarea_With_A_Mistake_Is_Level_With_The_First_Line()
	{
		// Arrange
		using var client = await StartAsync();

		// Act
		var styles = await client.GetStringAsync("/site.css", Ct);

		// Assert
		Assert.Matches(
			@"textarea\.form-control\.is-invalid \{[^}]*: top var\(--tblr-btn-input-padding-y\) [^;}]*!important;",
			styles);
	}

	[Fact]
	public async Task Each_Record_And_Zone_File_Can_Be_Copied()
	{
		// Arrange
		using var client = await StartAsync();
		var zone = await SaveZoneAsync(text: "say \"<b>\" & go");

		// Act
		var page = await client.GetStringAsync($"/zones/{zone.Id}", Ct);
		var file = await client.GetStringAsync($"/zones/{zone.Id}/file", Ct);

		// Assert: the text is encoded, so a quote in it can't end the attribute
		var copied = Regex.Matches(page, "data-copy=\"([^\"]*)\"[^>]+aria-label=\"Copy the ([^\"]+)\"")
			.Select(x => (x.Groups[2].Value, WebUtility.HtmlDecode(x.Groups[1].Value)));
		Assert.Equal(
			[
				("short name", "@"), ("full name", "example.com"), ("data", "192.0.2.1"),
				("short name", "@"), ("full name", "example.com"), ("data", "say \"<b>\" & go"),
				("short name", "@"), ("full name", "example.com"), ("data", "ns1.first-ns.de."),
			],
			copied);
		Assert.Contains("data-copy-from=\"zone-text\"", file);
		Assert.Contains("<pre id=\"zone-text\">", file);
	}

	// their replies replace the same row, so the last click must win, or a form could open again after Cancel. The address
	// is the form's own if it was opened as a page (#75)
	[Fact]
	public async Task Cancel_Shares_A_Queue_With_The_Fields_That_Load_The_Form_Again()
	{
		// Arrange
		using var client = await StartAsync();
		var zone = await SaveZoneAsync();

		// Act
		var page = await client.GetStringAsync($"/zones/{zone.Id}/records/new", Ct);

		// Assert
		var cancel = Assert.Single(Regex.Matches(page, "<a [^>]*data-close")).Value;
		Assert.Contains("hx-sync=\"#main:replace\"", cancel);
		Assert.Contains("hx-replace-url=\"true\"", cancel);
		var reloads = Regex.Matches(page, "<(input|select)[^>]* hx-get=[^>]*").Select(x => x.Value).ToArray();
		Assert.NotEmpty(reloads);
		Assert.All(reloads, x => Assert.Contains("hx-sync=\"#main:replace\"", x));
	}

	[Theory]
	[InlineData(FieldKind.Text)]
	[InlineData(FieldKind.LongText)]
	[InlineData(FieldKind.Number)]
	[InlineData(FieldKind.Lines)]
	[InlineData(FieldKind.Select)]
	[InlineData(FieldKind.Ticks)]
	public void The_Cursor_Can_Start_In_Every_Kind_Of_Field(FieldKind kind)
	{
		// Arrange
		var field = new FormField("key", "Label", kind, "") { Focus = true, Choices = [new("yes", "Yes", false)] };

		// Act
		var html = Assert.IsType<HtmlReply>(
			Reply.Html(Views.ZoneForm(new("Title", "/", "Save", "/", [field]), "ben")).AssertOk()).Content!;

		// Assert
		Assert.Matches("<(input|select|textarea)[^>]* autofocus", html);
	}

	// Tabler puts its own list over the select, and the list goes in the body because a table would cut it off (#82)
	[Fact]
	public async Task A_Choice_Is_A_Styled_List_Over_A_Real_Select()
	{
		// Arrange
		using var client = await StartAsync();
		var zone = await SaveZoneAsync();

		// Act
		var page = await client.GetStringAsync($"/zones/{zone.Id}/records/{zone.Records[0].Id}", Ct);

		// Assert
		var select = Assert.Single(Regex.Matches(page, "<select[^>]* name=\"ttl\"[^>]*>")).Value;
		Assert.Contains("data-bs-toggle=\"combobox\"", select);
		Assert.Contains("data-bs-container=\"body\"", select);
	}

	// with a queue each, two quick clicks open two forms, and saving one loses what was typed in the other (#75)
	[Fact]
	public async Task Links_That_Open_A_Form_Share_One_Queue()
	{
		// Arrange
		using var client = await StartAsync();
		var zone = await SaveZoneAsync();

		// Act
		var page = await client.GetStringAsync($"/zones/{zone.Id}", Ct);

		// Assert
		var links = Regex.Matches(page, "<a [^>]*data-open").Select(x => x.Value).ToArray();
		Assert.True(links.Length > 1);
		Assert.All(links, x => Assert.Contains("hx-sync=\"body:replace\"", x));
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public void The_Status_Is_Closed_With_A_Tick_Only_When_Everything_Is_Up_To_Date(bool upToDate, bool open)
	{
		// Arrange
		var page = new ZonePage(
			"example.com", "1", "1 hour", "Hetzner", Pending: false, new("Checked now", upToDate, []), [], [], [],
			"/new", M.None, []);

		// Act
		var html = Assert.IsType<HtmlReply>(Reply.Html(Views.Zone(page, "ben")).AssertOk()).Content!;

		// Assert
		Assert.Equal(open, Regex.IsMatch(html, "<details[^>]* open>"));
		Assert.Equal(!open, html.Contains("everything is up to date"));
	}

	// a link to an ID that isn't there goes to the top of the page, and nothing says so (#195)
	[Fact]
	public void A_Notice_Links_To_The_Steps_For_Its_Provider()
	{
		// Arrange
		var setup = new ProviderSetup(
			"provider-2", "Hetzner", "See", false, M.None, [], new PageLink("Make a new key", "/key"));
		var notice = new PageLink("Hetzner needs setting up:", Links.Setup(1, setup.Id));
		var zone = new ZonePage(
			"example.com", "1", "1 hour", "Hetzner", Pending: false, new("Checked now", false, []), [notice], [], [],
			"/new", M.None, []);
		var settings = new SettingsPage(new("Settings", "/settings", "Save", "/", []), Pending: false, [setup]);

		// Act
		var from = Assert.IsType<HtmlReply>(Reply.Html(Views.Zone(zone, "ben")).AssertOk()).Content!;
		var to = Assert.IsType<HtmlReply>(Reply.Html(Views.Settings(settings, "ben")).AssertOk()).Content!;

		// Assert
		Assert.Matches("Hetzner needs setting up: see <a [^>]*href=\"/zones/1/settings#provider-2\"", from);
		Assert.Matches("<details [^>]*id=\"provider-2\"[^>]* open>", to);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void A_Provider_Has_A_Tick_By_Its_Steps_Only_When_It_Is_Up_To_Date(bool upToDate)
	{
		// Arrange
		var setup = new ProviderSetup(
			"provider-1", "Hetzner", upToDate ? M.None : "See", upToDate, M.None, [],
			new PageLink("Make a new key", "/key"));
		var page = new SettingsPage(new("Settings", "/settings", "Save", "/", []), Pending: false, [setup]);

		// Act
		var html = Assert.IsType<HtmlReply>(Reply.Html(Views.Settings(page, "ben")).AssertOk()).Content!;

		// Assert
		Assert.Equal(!upToDate, Regex.IsMatch(html, "<details[^>]* open>"));
		Assert.Equal(upToDate, html.Contains("the provider is up to date"));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void A_Provider_Without_TSIG_Has_No_Link_To_Make_A_Key(bool supportsTsig)
	{
		// Arrange
		var setup = new ProviderSetup(
			"provider-1", "Mine", M.None, true, M.None, [],
			supportsTsig ? new PageLink("Make a new key", "/key") : M.None);
		var page = new SettingsPage(new("Settings", "/settings", "Save", "/", []), Pending: false, [setup]);

		// Act
		var html = Assert.IsType<HtmlReply>(Reply.Html(Views.Settings(page, "ben")).AssertOk()).Content!;

		// Assert
		Assert.Equal(supportsTsig, html.Contains("href=\"/key\""));
	}

	// or unticking it would show no warning until it is saved (#215)
	[Fact]
	public async Task Unticking_TSIG_On_Either_Form_Loads_It_Again_With_A_Warning()
	{
		// Arrange
		using var client = await StartAsync();
		using var added = await client.PostAsync(
			"/providers/new", Form(("kind", "Other"), ("name", "Mine"), ("nameservers", "ns1.example.net")), Ct);

		foreach (var (url, query) in new[] { ("/providers/new", "kind=Other&"), ("/providers/1", "") })
		{
			// Act
			var before = await client.GetStringAsync($"{url}?{query}", Ct);
			var after = await client.GetStringAsync($"{url}?{query}name=Typed&tsig-asked=yes", Ct);

			// Assert
			Assert.Contains($"hx-get=\"{url}\"", before);
			Assert.DoesNotContain("If someone broke into the remote", before);
			Assert.Contains("If someone broke into the remote", after);
			Assert.Contains("value=\"Typed\"", after);
		}
	}

	[Fact]
	public async Task A_Provider_Can_Be_Deleted_From_Its_Page_But_The_Last_One_Cannot()
	{
		// Arrange
		using var client = await StartAsync();
		using var first = await client.PostAsync("/providers/new", Hetzner(), Ct);
		using var second = await client.PostAsync("/providers/new", Form(("kind", "NineteenEightyFour")), Ct);

		// Act
		var edit = await client.GetStringAsync("/providers/1", Ct);
		var form = await client.GetStringAsync("/providers/1/delete", Ct);
		using var deleted = await client.PostAsync("/providers/1/delete", Form(), Ct);
		var list = await client.GetStringAsync("/providers", Ct);
		var last = await client.GetStringAsync("/providers/2", Ct);
		var refused = await client.GetStringAsync("/providers/2/delete", Ct);

		// Assert
		Assert.Contains("<a class=\"btn btn-red-on-hover\" href=\"/providers/1/delete\">Delete</a>", edit);
		Assert.Contains("type=\"submit\">Delete</button>", form);
		Assert.DoesNotContain("href=\"/providers/1\"", list);
		Assert.Contains("href=\"/providers/2\"", list);
		Assert.Contains("href=\"/providers/2/delete\">Delete</a>", last);
		Assert.Contains("is the only provider", refused);
		Assert.DoesNotContain("type=\"submit\">Delete</button>", refused);
	}

	[Fact]
	public async Task A_List_With_Nothing_In_It_Shows_What_To_Do_Next_And_No_Table()
	{
		// Arrange
		using var client = await StartAsync();

		// Act
		var noProviders = new[] { await client.GetStringAsync("/", Ct), await client.GetStringAsync("/providers", Ct) };
		using var added = await client.PostAsync("/providers/new", Hetzner(), Ct);
		var noZones = await client.GetStringAsync("/", Ct);
		var providers = await client.GetStringAsync("/providers", Ct);
		await SaveZoneAsync("Other");
		var zones = await client.GetStringAsync("/", Ct);

		// Assert
		Assert.All(noProviders, x => Assert.Equal((false, "/providers/new"), Shown(x)));
		Assert.Equal((false, "/zones/import /zones/new"), Shown(noZones));
		Assert.Equal((true, "/providers/new"), Shown(providers));
		Assert.Equal((true, "/zones/import /zones/new"), Shown(zones));

		// whether there is a table, and where the buttons go
		static (bool Table, string Buttons) Shown(string page) =>
			(page.Contains("<table"),
				string.Join(
					' ',
					Regex.Matches(page, "class=\"btn[^\"]*\" href=\"([^\"]+)\"").Select(x => x.Groups[1].Value)));
	}

	[Fact]
	public async Task Each_Page_Has_Its_Own_Title()
	{
		// Arrange
		using var client = await StartAsync();
		client.DefaultRequestHeaders.Add("Accept", "text/html");
		var zone = await SaveZoneAsync("A & B");
		var provider = zone.Providers[0].Provider.Id;
		var expected = new Dictionary<string, string>
		{
			["/"] = "Zones",
			[$"/?provider={provider}"] = "Zones at A & B",
			["/zones/new"] = "Add a zone | Zones",
			["/zones/import"] = "Import a zone | Zones",
			[$"/zones/{zone.Id}"] = "example.com | Zones",
			[$"/zones/{zone.Id}/records/{zone.Records[0].Id}"] = "example.com | Zones", // it opens in the zone's page
			[$"/zones/{zone.Id}/file"] = "Zone file for example.com | Zones",
			[$"/zones/{zone.Id}/settings"] = "Settings of example.com | Zones",
			[$"/zones/{zone.Id}/history"] = "History of example.com | Zones",
			[$"/zones/{zone.Id}/remove"] = "Remove example.com | Zones",
			["/providers"] = "Providers",
			["/providers/new"] = "Add a provider | Providers",
			[$"/providers/{provider}"] = "A & B | Providers",
			[$"/providers/{provider}/delete"] = "Delete A & B | Providers",
			["/activity"] = "Activity",
			["/status"] = "Status",
			["/nowhere"] = "Error 404",
		};

		// Act
		var titles = new Dictionary<string, string>();
		foreach (var path in expected.Keys)
		{
			using var response = await client.GetAsync(path, Ct);
			var page = await response.Content.ReadAsStringAsync(Ct);
			titles[path] = WebUtility.HtmlDecode(Regex.Match(page, "<title>([^<]*)</title>").Groups[1].Value);
		}

		// Assert
		Assert.Equal(expected.ToDictionary(x => x.Key, x => $"{x.Value} | Rivendell"), titles);
	}

	[Fact]
	public async Task Zones_Can_Be_Filtered_From_A_Providers_Pill_And_Its_Number_Of_Zones()
	{
		// Arrange
		using var client = await StartAsync();
		using var unused = await client.PostAsync("/providers/new", Hetzner(), Ct);
		var zone = await SaveZoneAsync("Other");
		var url = $"/?provider={zone.Providers[0].Provider.Id}";

		// Act
		var all = await client.GetStringAsync("/", Ct);
		var filtered = await client.GetStringAsync(url, Ct);
		var none = await client.GetStringAsync("/?provider=1", Ct);
		var providers = await client.GetStringAsync("/providers", Ct);
		using var missing = await client.GetAsync("/?provider=99", Ct);

		// Assert
		Assert.Matches($"<a class=\"badge [^\"]*\" href=\"{Regex.Escape(url)}\"", all);
		Assert.Matches("<span class=\"badge [^\"]*\"[^>]*>Home ", all);
		Assert.DoesNotContain(">Show all</a>", all);
		Assert.Contains(">Zones at Other</h1>", filtered);
		Assert.Contains(">example.com</a>", filtered);
		Assert.Contains("href=\"/\">Show all</a>", filtered);
		Assert.Contains("No zone uses this provider", none);
		Assert.Contains("href=\"/\">Show all</a>", none);
		Assert.Contains($"<a href=\"{url}\">1<", providers);
		Assert.Contains("<td>0</td>", providers);
		Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
	}

	[Fact]
	public async Task Each_List_With_Pages_Shows_The_One_In_The_Address()
	{
		// Arrange
		using var client = await StartAsync();
		var zone = await SaveZoneAsync();
		var history = $"/zones/{zone.Id}/history";

		// Act
		var first = new[]
		{
			await client.GetStringAsync("/activity", Ct), await client.GetStringAsync(history, Ct),
			await client.GetStringAsync("/", Ct),
		};
		var second = new[]
		{
			await client.GetStringAsync("/activity?page=2", Ct), await client.GetStringAsync($"{history}?page=2", Ct),
			await client.GetStringAsync("/?page=2", Ct),
		};
		using var wrong = await client.GetAsync("/activity?page=x", Ct);

		// Assert: there is too little here for a second page, so only it has a link, back to the first
		Assert.All(first, x => Assert.DoesNotContain("card-footer", x));
		Assert.All(second, x => Assert.Contains("Page 2", x));
		Assert.Contains("href=\"/activity\">Previous</a>", second[0]);
		Assert.Contains($"href=\"{history}\">Previous</a>", second[1]);
		Assert.Contains("href=\"/\">Previous</a>", second[2]);
		Assert.All(second, x => Assert.DoesNotContain(">Next</a>", x));
		Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
	}

	[Theory]
	[InlineData("/zones/1")]
	[InlineData("/zones/x")]
	[InlineData("/zones/1/records/1")]
	[InlineData("/zones/1/providers/1/key")]
	[InlineData("/zones/1/history")]
	[InlineData("/zones/1/history/1")]
	[InlineData("/zones/1/history/1/run")]
	[InlineData("/zones/1/history/1/changes/1")]
	[InlineData("/providers/1")]
	[InlineData("/providers/1/delete")]
	public async Task A_Page_About_Something_That_Does_Not_Exist_Is_Not_Found(string path)
	{
		// Arrange
		using var client = await StartAsync();

		// Act
		using var response = await client.GetAsync(path, Ct);

		// Assert
		Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
	}

	[Theory]
	[InlineData("/nowhere", HttpStatusCode.NotFound, "Not Found")]
	[InlineData("/zones/x", HttpStatusCode.NotFound, "Not Found")]
	[InlineData("/zones/1", HttpStatusCode.NotFound, "There is no zone with ID 1")]
	[InlineData("/zones/1/records/1/delete", HttpStatusCode.MethodNotAllowed, "Allowed methods: POST")]
	public async Task A_Browser_Is_Shown_A_Page_When_Something_Is_Wrong(
		string path,
		HttpStatusCode status,
		string message)
	{
		// Arrange: htmx asks for the same type
		using var client = await StartAsync();
		client.DefaultRequestHeaders.Add("Accept", "text/html");

		// Act
		using var response = await client.GetAsync(path, Ct);

		// Assert
		var page = await response.Content.ReadAsStringAsync(Ct);
		Assert.Equal(status, response.StatusCode);
		Assert.Contains("id=\"main\"", page);
		Assert.Contains(message, page);
	}

	// one for each record that is ticked, and ASP.NET's own limit is 1024 values in a form (#227)
	[Fact]
	public async Task A_Large_Zone_Can_Be_Imported()
	{
		// Arrange
		using var client = await StartAsync();
		using var form = Form([.. Enumerable.Range(1, 5000).Select(x => ("records", $"-{x}"))]);

		// Act
		using var response = await client.PostAsync("/zones/import", form, Ct);

		// Assert: it was read, and refused only because it has no name or zone file
		Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
	}

	private static string ShownUser(string page) =>
		WebUtility.HtmlDecode(Regex.Match(page, "Logged in as </span>([^<]*)</span>").Groups[1].Value);

	private async Task<HttpClient> StartAsync(
		string user = "ben",
		string environment = "Production",
		string standIn = "",
		string secret = ProxySecret,
		string? sent = ProxySecret)
	{
		var app = new Merlin.App(
		[
			"--urls=http://127.0.0.1:0",
			$"--environment={environment}",
			$"--contentRoot={folder.FullName}",
			$"--webroot={Path.Combine(AppContext.BaseDirectory, "wwwroot")}",
			$"--Rivendell:Database={Database}",
			$"--Rivendell:BindDirectory={folder.FullName}",
			$"--Rivendell:DevUser={standIn}",
			$"--Rivendell:ProxySecret={secret}",
			$"--Rivendell:Relay={NoRelay}",
			$"--Rivendell:BackupDirectory={Path.Combine(folder.FullName, "backup")}",
		]);
		app.Builder.Logging.ClearProviders();

		var settings = Config.ReadSettings(app.Builder.Configuration);
		(await Migrator.MigrateAsync(settings.ConnectionString, Ct)).AssertOk();
		Site.Configure(app, new(settings));

		var running = await app.StartAsync();
		apps.Add(running);

		var client = new HttpClient { BaseAddress = running.Address };
		if (user.Length > 0)
		{
			client.DefaultRequestHeaders.Add("X-authentik-username", user);
		}

		if (sent is not null)
		{
			client.DefaultRequestHeaders.Add(Guard.SecretHeader, sent);
		}

		return client;
	}

	// straight into the database, because publishing needs BIND's tools, with an earlier version in its history
	private async Task<Zone> SaveZoneAsync(string providerName = "Hetzner", string text = "")
	{
		var name = DomainName.Parse("example.com").AssertOk();
		return (await Db.WriteAsync(
			$"Data Source={Database}",
			async tx =>
			{
				var provider = (await ProviderStore.SaveAsync(
					tx,
					new(0, ProviderKind.Other, providerName, [DomainName.Parse("ns1.first-ns.de").AssertOk()], [], [], []),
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
						[new(provider, new("test-xfr", "a+b/c="))],
						[
							new(-1, OwnerName.Apex, 3600, new A(IPAddress.Parse("192.0.2.1")), M.None, M.None),
							.. text.Length > 0
								? [new Domain.Record(-1, OwnerName.Apex, 3600, new Txt(text), M.None, M.None)]
								: ImmutableArray<Domain.Record>.Empty,
						]),
					DateTimeOffset.UnixEpoch,
					Ct)).AssertOk();
				(await SnapshotStore.AddAsync(
					tx,
					zone with { Serial = 2026121800 },
					"the old file",
					"edit",
					DateTimeOffset.UnixEpoch,
					Ct)).AssertOk();
				(await SnapshotStore.AddAsync(tx, zone, "the new file", "edit", DateTimeOffset.UnixEpoch, Ct)).AssertOk();
				return R.Wrap(zone);
			},
			Ct)).AssertOk();
	}

	private static FormUrlEncodedContent Hetzner() =>
		Form(("kind", "Hetzner"));

	private static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
		new(fields.Select(x => KeyValuePair.Create(x.Key, x.Value)));
}

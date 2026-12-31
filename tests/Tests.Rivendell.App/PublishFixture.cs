// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using Microsoft.Data.Sqlite;
using Rivendell.Bind;
using Rivendell.Data;
using Rivendell.Domain;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.App.Tests;

/// <summary>
/// The publish pipeline with a real database and real files, in a temporary folder, and BIND's tools replaced.
/// </summary>
internal sealed class PublishFixture : IDisposable
{
	internal static readonly DateTimeOffset Now =
		new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

	internal static readonly IPAddress Primary =
		IPAddress.Parse("198.51.100.1");

	private readonly DirectoryInfo folder =
		Directory.CreateTempSubdirectory("rivendell-tests-");

	static PublishFixture() =>
		Db.Init();

	private PublishFixture() =>
		Deps = App.Deps.ForPublish(Settings, RunAsync, () => Checks++) with { Now = () => Now };

	internal static CancellationToken Ct =>
		TestContext.Current.CancellationToken;

	internal string Database =>
		$"Data Source={Path.Combine(folder.FullName, "test.db")};Pooling=False";

	internal BindPaths Paths =>
		new(Path.Combine(folder.FullName, "bind"));

	/// <summary>
	/// Gets the folder of the keys that were made before the app made them.
	/// </summary>
	internal string Keys =>
		Path.Combine(folder.FullName, "keys");

	internal PublishDeps Deps { get; set; }

	internal Settings Settings =>
		new(
			Database,
			Paths.Directory,
			new(IPAddress.Loopback, 5353),
			new("http://127.0.0.1:1"),
			Primary,
			Keys,
			M.None,
			Alerter.DefaultBindLimit,
			Path.Combine(folder.FullName, "backup"),
			GetBackups.DefaultKeepFor);

	/// <summary>
	/// Gets the dependencies of the zone, record and provider pages, with the same database, files and tools.
	/// </summary>
	internal EditorDeps Editor =>
		App.Deps.ForEditor(Settings, RunAsync, PublishAsync, _ => Seen);

	/// <summary>
	/// Gets or sets what the last status check found, about any zone.
	/// </summary>
	internal Maybe<Observation> Seen { get; set; }

	/// <summary>
	/// Gets how many times a status check was asked for.
	/// </summary>
	internal int Checks { get; private set; }

	/// <summary>
	/// Gets the tools that were run: the name, then the first argument of an rndc command and any zone.
	/// </summary>
	internal List<string> Calls { get; } =
		[];

	/// <summary>
	/// Gets the tools that fail, such as <c>named-checkzone</c> or <c>rndc reload</c>.
	/// </summary>
	internal HashSet<string> Broken { get; } =
		[];

	internal static async Task<PublishFixture> CreateAsync()
	{
		var fixture = new PublishFixture();
		(await Migrator.MigrateAsync(fixture.Database, Ct)).AssertOk();
		return fixture;
	}

	internal Task<Result<Published>> PublishAsync(PublishRequest request) =>
		Publish.HandleAsync(request, Deps, Ct);

	/// <summary>
	/// Add the example zone with a name, then forget the tools that were run.
	/// </summary>
	internal async Task<Zone> AddAsync(string name = "example.com")
	{
		var zone = (await PublishAsync(await NewZoneAsync(name))).AssertOk().Zones[0];
		Calls.Clear();
		return zone;
	}

	internal async Task<AddZone> NewZoneAsync(string name = "example.com")
	{
		var saved = (await Db.ReadAsync(Database, tx => ProviderStore.AllAsync(tx, Ct), Ct)).AssertOk();
		var provider = saved.IsEmpty
			? (await WriteAsync(tx => ProviderStore.SaveAsync(tx, Hetzner with { Id = 0 }, Ct))).AssertOk()
			: saved[0];
		return new(
			With(Rec(-1, "www", "A", "192.0.2.1")) with { Name = Name(name), Serial = 0, Providers = [Use(provider)] },
			PublishReason.Import);
	}

	/// <summary>
	/// Return a change that replaces the zone's records with one address.
	/// </summary>
	internal static EditZone SetAddress(Zone zone, string address, string reason = PublishReason.Edit) =>
		new(zone.Id, x => x with { Records = [Rec(-1, "www", "A", address)] }, reason);

	internal async Task<List<string>> SyncAsync()
	{
		var log = new List<string>();
		await Sync.RunAsync(Deps, f => log.Add(f.ToString()), Ct);
		return log;
	}

	internal async Task<Zone> LoadAsync(long id) =>
		(await Db.ReadAsync(Database, tx => ZoneStore.LoadAsync(tx, id, Ct), Ct)).AssertOk();

	internal async Task<IEnumerable<Snapshot>> HistoryAsync(long id) =>
		(await Db.ReadAsync(Database, tx => SnapshotStore.ListAsync(tx, id, Ct), Ct)).AssertOk();

	internal async Task<IEnumerable<string>> PendingAsync() =>
		(await Deps.Pending(Ct)).AssertOk().Select(x => x.Value);

	internal Task<Result<T>> WriteAsync<T>(Func<SqliteTransaction, Task<Result<T>>> f) =>
		Db.WriteAsync(Database, f, Ct);

	internal string ZoneText(string name = "example.com") =>
		File.ReadAllText(Paths.ZonePath(Name(name)));

	internal string ConfText() =>
		File.ReadAllText(Paths.ConfPath);

	/// <summary>
	/// Assert that the database, zone file and zones.conf hold what was there before.
	/// </summary>
	internal async Task AssertUnchangedAsync(Zone before, string zoneText, string confText)
	{
		Assert.Equal(before.Serial, (await LoadAsync(before.Id)).Serial);
		Assert.Single(await HistoryAsync(before.Id));
		Assert.Empty(await PendingAsync());
		Assert.Equal(zoneText, ZoneText());
		Assert.Equal(confText, ConfText());
	}

	/// <summary>
	/// Return everything a publish can change, as text to compare: every provider and zone, the number of times each
	/// zone was published, the zones that are pending, and the files that BIND reads.
	/// </summary>
	internal async Task<List<string>> StateAsync()
	{
		var providers = (await Db.ReadAsync(Database, tx => ProviderStore.AllAsync(tx, Ct), Ct)).AssertOk();
		var zones = (await Deps.Zones(Ct)).AssertOk();
		var state = providers
			.Select(x => $"{x.Name} {string.Join(' ', x.NsNames)} {string.Join(' ', x.TransferIps)}")
			.ToList();
		foreach (var zone in zones)
		{
			state.Add($"{zone.Name} {zone.Serial} {(await HistoryAsync(zone.Id)).Count()}");
			state.Add(await File.ReadAllTextAsync(Paths.ZonePath(zone.Name), Ct));
		}

		return [.. state, .. await PendingAsync(), ConfText()];
	}

	public void Dispose() =>
		folder.Delete(recursive: true);

	private Task<Result<ProcessOutput>> RunAsync(string tool, IReadOnlyList<string> args, CancellationToken ct)
	{
		Calls.Add(tool == "rndc" ? $"{tool} {string.Join(' ', args)}" : tool);
		var broken = Broken.Contains(tool) || Broken.Contains($"{tool} {args[0]}");
		var text = tool == "named-compilezone" ? File.ReadAllText(args[^1]) : ""; // the tests give it the full form
		return R.Wrap(new ProcessOutput(broken ? 1 : 0, text, broken ? "it is broken" : "")).AsTask();
	}
}

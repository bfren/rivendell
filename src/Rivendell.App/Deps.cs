// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Security.Cryptography;
using Rivendell.Bind;
using Rivendell.Data;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// Builds handler dependencies from the real effects.
/// </summary>
public static class Deps
{
	// as many as hmac-sha256 makes, which is what tsig-keygen uses
	private const int KeyBytes =
		32;

	/// <summary>
	/// Return the dependencies of <see cref="GetStatus"/>: the real database, <c>dig</c>, the system clock, and what the
	/// checkers last found. The app counts as started when this is called.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <param name="system">Holds what was last found about the tunnel, the remote and BIND.</param>
	/// <param name="checker">Holds what the last status check found about each zone.</param>
	/// <returns>Functions that run each effect when called.</returns>
	public static StatusDeps ForStatus(Settings settings, SystemChecker system, Checker checker) =>
		new(
			SqliteVersion: ct => Db.VersionAsync(settings.ConnectionString, ct),
			DigVersion: Tools.DigVersionAsync,
			Found: () => system.Found,
			Home: ct => Db.ReadAsync(settings.ConnectionString, tx => HomeIpStore.LastAsync(tx, ct), ct),
			Zones: ct => Db.ReadAsync(settings.ConnectionString, tx => ZoneStore.AllAsync(tx, ct), ct),
			Pending: ct => Db.ReadAsync(settings.ConnectionString, tx => PendingStore.AllAsync(tx, ct), ct),
			Seen: checker.Find,
			Activity: (skip, count, ct) => Db.ReadAsync(
				settings.ConnectionString,
				tx => ActivityStore.LatestAsync(tx, skip, count, ct),
				ct),
			Started: DateTimeOffset.UtcNow,
			Now: () => DateTimeOffset.UtcNow,
			TestHome: ForTestAlert(settings),
			TestRemote: ct => Relay.TestAlertAsync(settings.Relay, ct));

	/// <summary>
	/// Return the dependencies of <see cref="GetBackups"/>: the real folder.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <returns>Functions that run each effect when called, and how long backups are kept.</returns>
	public static BackupsDeps ForBackups(Settings settings) =>
		new(
			Names: () => R.Try<ImmutableArray<string>>(() => [.. BackupFolders(settings).Select(x => x.Name)]),
			// setup.nu writes it beside the backup, which the app can't open (#295)
			Reason: name => R.Try(() => File.ReadAllText(Path.Combine(settings.BackupDirectory, $".{name}.reason")))
				.Match(fFail: _ => M.None, fOk: x => M.Wrap(x.Trim())),
			KeepFor: settings.BackupKeepFor);

	/// <summary>
	/// Return what <see cref="StatusLog"/> saves its entries with: the real database.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <returns>A function that saves entries when called, all or none.</returns>
	public static Func<ImmutableArray<ActivityEntry>, CancellationToken, Task<Result<bool>>> ForStatusLog(
		Settings settings) =>
		(entries, ct) => Db.WriteAsync(
			settings.ConnectionString,
			tx => entries.Select(x => ActivityStore.AddAsync(tx, x, ct)).CollectAsync().MapAsync(_ => true),
			ct);

	/// <summary>
	/// Return what sends a test alert from home.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <returns>A function that sends it when called, or <c>None</c> if there is nowhere to send alerts.</returns>
	public static Maybe<Func<CancellationToken, Task<Result<bool>>>> ForTestAlert(Settings settings) =>
		settings.Ntfy.Map<NtfyTopic, Func<CancellationToken, Task<Result<bool>>>>(topic =>
			ct => Ntfy.SendAsync(topic, TestAlert.Text, ct));

	/// <summary>
	/// Return the dependencies of <see cref="SystemChecker"/>: the relay and BIND.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <returns>Functions that run each effect when called.</returns>
	public static SystemCheckDeps ForSystemCheck(Settings settings) =>
		new(
			Endpoints: ct => Relay.EndpointsAsync(settings.Relay, ct),
			RemoteVersion: ct => Relay.VersionAsync(settings.Relay, ct),
			Secondaries: ct => Relay.SecondariesAsync(settings.Relay, ct),
			Bind: ct => Rndc.StatusAsync(Proc.RunAsync, ct),
			Now: () => DateTimeOffset.UtcNow);

	/// <summary>
	/// Return the dependencies of <see cref="Publish"/> and <see cref="Sync"/>: the real database, files and BIND.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <param name="checker">Checks every zone after a change.</param>
	/// <returns>Functions that run each effect when called.</returns>
	public static PublishDeps ForPublish(Settings settings, Checker checker) =>
		ForPublish(settings, Proc.RunAsync, checker.Request);

	/// <summary>
	/// Return the dependencies of <see cref="Checker"/>: the real database and <c>dig</c>.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <returns>Functions that run each effect when called.</returns>
	public static CheckDeps ForCheck(Settings settings) =>
		new(
			Zones: ct => Db.ReadAsync(settings.ConnectionString, tx => ZoneStore.AllAsync(tx, ct), ct),
			HomeSerial: (zone, ct) => Dig.SerialAsync(Proc.RunAsync, settings.HomeServer, zone, ct),
			Serial: (server, zone, ct) => Dig.SerialAsync(Proc.RunAsync, new(server, Dig.Port), zone, ct),
			Delegation: (zone, ct) => Dig.DelegationAsync(Proc.RunAsync, zone, ct),
			Now: () => DateTimeOffset.UtcNow);

	/// <summary>
	/// Return the dependencies of <see cref="Alerter"/>: the real database, BIND, the backups, ntfy, and what the
	/// checker last found.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <param name="topic">Where to send alerts.</param>
	/// <param name="checker">Holds what the last status check found about each zone.</param>
	/// <returns>Functions that run each effect when called.</returns>
	public static AlertDeps ForAlerts(Settings settings, NtfyTopic topic, Checker checker) =>
		new(
			Zones: ct => Db.ReadAsync(settings.ConnectionString, tx => ZoneStore.AllAsync(tx, ct), ct),
			Pending: ct => Db.ReadAsync(settings.ConnectionString, tx => PendingStore.AllAsync(tx, ct), ct),
			Loaded: (zone, ct) => Rndc.LoadedSerialAsync(Proc.RunAsync, zone, ct),
			Seen: checker.Find,
			// when the folder was written and not its name, which is in the server's time zone
			NewestBackup: () => R.Try(() => BackupFolders(settings)
				.Where(x => GetBackups.IsBackup(x.Name))
				.Select(x => new DateTimeOffset(x.LastWriteTimeUtc))
				.OrderDescending()
				.FirstOrNone()),
			Send: (text, ct) => Ntfy.SendAsync(topic, text, ct),
			Now: () => DateTimeOffset.UtcNow,
			BindLimit: settings.BindAlertAfter);

	/// <summary>
	/// Return the dependencies of <see cref="Ddns"/>: the relay, the real database and the publisher.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <param name="publisher">Makes every change.</param>
	/// <param name="system">Asks the relay, and remembers whether it answered.</param>
	/// <returns>Functions that run each effect when called.</returns>
	public static DdnsDeps ForDdns(Settings settings, Publisher publisher, SystemChecker system) =>
		new(
			Endpoints: system.EndpointsAsync,
			ReplaceLast: (address, ct) => Db.WriteAsync(
				settings.ConnectionString,
				tx => HomeIpStore.ReplaceAsync(tx, address, DateTimeOffset.UtcNow, ct),
				ct),
			Zones: ct => Db.ReadAsync(settings.ConnectionString, tx => ZoneStore.AllAsync(tx, ct), ct),
			Publish: publisher.PublishAsync);

	/// <summary>
	/// Return the dependencies of <see cref="Heartbeat"/>: the real database, the publisher and the system clock.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <param name="publisher">Makes every change.</param>
	/// <returns>Functions that run each effect when called.</returns>
	public static HeartbeatDeps ForHeartbeat(Settings settings, Publisher publisher) =>
		new(
			Zones: ct => Db.ReadAsync(settings.ConnectionString, tx => ZoneStore.AllAsync(tx, ct), ct),
			History: (zone, ct) =>
				Db.ReadAsync(settings.ConnectionString, tx => SnapshotStore.ListAsync(tx, zone, ct), ct),
			Publish: publisher.PublishAsync,
			Now: () => DateTimeOffset.UtcNow);

	/// <summary>
	/// Return the dependencies of the zone, record and provider pages: the real database, BIND's tools and
	/// the publisher.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <param name="publisher">Makes every change.</param>
	/// <param name="checker">Holds what the last status check found.</param>
	/// <returns>Functions that run each effect when called.</returns>
	public static EditorDeps ForEditor(Settings settings, Publisher publisher, Checker checker) =>
		ForEditor(settings, Proc.RunAsync, publisher.PublishAsync, checker.Find);

	/// <summary>
	/// Return the same, with another way to run BIND's tools and to make changes.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <param name="run">Runs a tool.</param>
	/// <param name="publish">Makes a change.</param>
	/// <param name="seen">Returns what the last status check found about the zone with an ID.</param>
	/// <returns>Functions that run each effect when called.</returns>
	internal static EditorDeps ForEditor(
		Settings settings,
		RunTool run,
		Func<PublishRequest, Task<Result<Published>>> publish,
		Func<long, Maybe<Observation>> seen)
	{
		var db = settings.ConnectionString;
		var paths = new BindPaths(settings.BindDirectory);

		return new(
			Zones: ct => Db.ReadAsync(db, tx => ZoneStore.AllAsync(tx, ct), ct),
			Zone: (id, ct) => Db.ReadAsync(db, tx => ZoneStore.LoadAsync(tx, id, ct), ct),
			History: (zone, ct) => Db.ReadAsync(db, tx => SnapshotStore.ListAsync(tx, zone, ct), ct),
			Snapshot: (zone, id, ct) => Db.ReadAsync(db, tx => SnapshotStore.LoadAsync(tx, zone, id, ct), ct),
			Providers: ct => Db.ReadAsync(db, tx => ProviderStore.AllAsync(tx, ct), ct),
			Pending: ct => Db.ReadAsync(db, tx => PendingStore.AllAsync(tx, ct), ct),
			Check: (zone, text, ct) => ZoneFiles.CheckZoneAsync(paths, run, zone, text, ct),
			Compile: (zone, text, ct) => ZoneFiles.CompileZoneAsync(paths, run, zone, text, ct),
			Publish: publish,
			Seen: seen,
			Transfers: ct => TransferLogFile.ReadAsync(paths, ct),
			HomeAddress: ct => Db.ReadAsync(db, tx => HomeIpStore.LastAsync(tx, ct), ct)
				.MapAsync(last => last.Map(x => x.Address)),
			MakeSecret: MakeSecret,
			PrimaryAddress: settings.PrimaryAddress);
	}

	/// <summary>
	/// Return what <see cref="ForPublish(Settings, Checker)"/> does, with another way to run BIND's tools and to ask
	/// for a status check.
	/// </summary>
	/// <param name="settings">App settings.</param>
	/// <param name="run">Runs a tool.</param>
	/// <param name="requestCheck">Asks for a status check.</param>
	/// <returns>Functions that run each effect when called.</returns>
	internal static PublishDeps ForPublish(Settings settings, RunTool run, Action requestCheck)
	{
		var db = settings.ConnectionString;
		var paths = new BindPaths(settings.BindDirectory);

		return new(
			Save: (f, ct) => Db.WriteAsync(db, f, ct),
			Zones: ct => Db.ReadAsync(db, tx => ZoneStore.AllAsync(tx, ct), ct),
			Pending: ct => Db.ReadAsync(db, tx => PendingStore.AllAsync(tx, ct), ct),
			MarkPending: (zone, ct) => Db.WriteAsync(db, tx => PendingStore.MarkAsync(tx, zone, ct), ct),
			ClearPending: (zone, ct) => Db.WriteAsync(db, tx => PendingStore.ClearAsync(tx, zone, ct), ct),
			ZoneIsCurrent: (zone, text, ct) => ZoneFiles.IsCurrentAsync(paths.ZonePath(zone), text, ct),
			PutZone: (zone, text, ct) => ZoneFiles.PutZoneAsync(paths, run, zone, text, ct),
			ConfIsCurrent: (zones, ct) =>
				ZoneFiles.IsCurrentAsync(paths.ConfPath, ZonesConf.Render(zones, paths), ct),
			PutConf: (zones, ct) => ZoneFiles.PutConfAsync(paths, run, zones, ct),
			Undo: ZoneFiles.Undo,
			Discard: ZoneFiles.Discard,
			RemoveFiles: zone => ZoneFiles.RemoveZone(paths, zone),
			Reconfig: ct => Rndc.ReconfigAsync(run, ct),
			Reload: (zone, ct) => Rndc.ReloadAsync(run, zone, ct),
			Notify: (zone, ct) => Rndc.NotifyAsync(run, zone, ct),
			MakeKey: (kind, zone) => TsigKey.NameFor(kind, zone, settings.PrimaryAddress, Guid.NewGuid())
				.Map(name => new TsigKey(name, MakeSecret())),
			RequestCheck: requestCheck,
			Now: () => DateTimeOffset.UtcNow);
	}

	private static IEnumerable<DirectoryInfo> BackupFolders(Settings settings) =>
		Directory.Exists(settings.BackupDirectory)
			? new DirectoryInfo(settings.BackupDirectory).EnumerateDirectories()
			: [];

	private static string MakeSecret() =>
		Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeyBytes));
}

// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// Builds everything the host needs, once. Lives here, not in the web project, which only knows about requests.
/// </summary>
public sealed class Composition
{
	/// <summary>
	/// Build everything.
	/// </summary>
	/// <param name="settings">App settings.</param>
	public Composition(Settings settings)
	{
		Checker = new(Deps.ForCheck(settings));
		SystemChecker = new(Deps.ForSystemCheck(settings));
		StatusDeps = Deps.ForStatus(settings, SystemChecker, Checker);
		BackupsDeps = Deps.ForBackups(settings);
		StatusLog = new(StatusDeps, Deps.ForStatusLog(settings));
		Publisher = new(Deps.ForPublish(settings, Checker));
		DdnsDeps = Deps.ForDdns(settings, Publisher, SystemChecker);
		HeartbeatDeps = Deps.ForHeartbeat(settings, Publisher);
		EditorDeps = Deps.ForEditor(settings, Publisher, Checker);
		Alerter = settings.Ntfy.Map(x => new Alerter(Deps.ForAlerts(settings, x, Checker)));
	}

	/// <summary>
	/// Gets the dependencies of the status page.
	/// </summary>
	public StatusDeps StatusDeps { get; }

	/// <summary>
	/// Gets the dependencies of the backups page.
	/// </summary>
	public BackupsDeps BackupsDeps { get; }

	/// <summary>
	/// Gets the one checker, which holds what it last found about each zone.
	/// </summary>
	public Checker Checker { get; }

	/// <summary>
	/// Gets the one system checker, which holds what was last found about the tunnel, the remote and BIND.
	/// </summary>
	public SystemChecker SystemChecker { get; }

	/// <summary>
	/// Gets the one status log, which holds what each status last was.
	/// </summary>
	public StatusLog StatusLog { get; }

	/// <summary>
	/// Gets the one publisher. Every change has to go through the same one, because it makes them in turn.
	/// </summary>
	public Publisher Publisher { get; }

	/// <summary>
	/// Gets the dependencies of <see cref="Ddns"/>.
	/// </summary>
	public DdnsDeps DdnsDeps { get; }

	/// <summary>
	/// Gets the dependencies of <see cref="Heartbeat"/>.
	/// </summary>
	public HeartbeatDeps HeartbeatDeps { get; }

	/// <summary>
	/// Gets the dependencies of the zone, record and provider pages.
	/// </summary>
	public EditorDeps EditorDeps { get; }

	/// <summary>
	/// Gets the one alerter, which holds what it has sent, or <c>None</c> if there is nowhere to send alerts.
	/// </summary>
	public Maybe<Alerter> Alerter { get; }
}

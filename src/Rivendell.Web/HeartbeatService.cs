// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.App;
using Wrap.Extensions;

namespace Rivendell.Web;

/// <summary>
/// Gives quiet zones a new serial while the app runs, and logs why they could not be.
/// </summary>
internal sealed class HeartbeatService(HeartbeatDeps deps, ILogger<HeartbeatService> logger) : BackgroundService
{
	protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
		Heartbeat.RunAsync(deps, Heartbeat.Interval, failure => logger.TryLog(failure), stoppingToken);
}

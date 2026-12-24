// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.App;
using Wrap.Extensions;

namespace Rivendell.Web;

/// <summary>
/// Adds changes of status to the activity while the app runs, and logs why they could not be saved.
/// </summary>
internal sealed class StatusLogService(
	StatusLog log,
	ILogger<StatusLogService> logger) : BackgroundService
{
	protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
		log.RunAsync(StatusLog.Interval, failure => logger.TryLog(failure), stoppingToken);
}

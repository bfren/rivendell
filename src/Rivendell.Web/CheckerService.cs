// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.App;
using Wrap.Extensions;

namespace Rivendell.Web;

/// <summary>
/// Runs the status checks while the app runs, and logs why they could not be made at all.
/// </summary>
internal sealed class CheckerService(Checker checker, ILogger<CheckerService> logger) : BackgroundService
{
	protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
		checker.RunAsync(Checker.Interval, Checker.SettleTime, failure => logger.TryLog(failure), stoppingToken);
}

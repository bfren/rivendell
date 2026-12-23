// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.App;
using Wrap.Extensions;

namespace Rivendell.Web;

/// <summary>
/// Checks the remote's version and BIND while the app runs, and logs why they could not be checked at all.
/// </summary>
internal sealed class SystemCheckerService(
	SystemChecker checker,
	ILogger<SystemCheckerService> logger) : BackgroundService
{
	protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
		checker.RunAsync(SystemChecker.Interval, failure => logger.TryLog(failure), stoppingToken);
}

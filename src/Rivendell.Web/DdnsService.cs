// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.App;
using Wrap.Extensions;

namespace Rivendell.Web;

/// <summary>
/// Keeps DDNS records up to date while the app runs, and logs why they could not be.
/// </summary>
internal sealed class DdnsService(DdnsDeps deps, ILogger<DdnsService> logger) : BackgroundService
{
	protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
		Ddns.RunAsync(deps, Ddns.Interval, failure => logger.TryLog(failure), stoppingToken);
}

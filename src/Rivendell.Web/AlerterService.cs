// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.App;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Web;

/// <summary>
/// Sends alerts while the app runs, if it has been told where to, and logs why they could not be sent.
/// </summary>
internal sealed partial class AlerterService(
	Maybe<Alerter> alerter,
	ILogger<AlerterService> logger) : BackgroundService
{
	protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
		alerter.Match(
			fNone: () =>
			{
				LogNoAlerts(logger);
				return Task.CompletedTask;
			},
			fSome: x => x.RunAsync(Alerter.Interval, failure => logger.TryLog(failure), stoppingToken));

	[LoggerMessage(LogLevel.Information, "No alerts will be sent, because Rivendell__NtfyUrl is not set.")]
	private static partial void LogNoAlerts(ILogger logger);
}

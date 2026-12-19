// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.App;
using Wrap.Extensions;

namespace Rivendell.Web;

/// <summary>
/// Runs the publisher while the app runs, and logs what it can't tell anyone else.
/// </summary>
internal sealed class PublisherService(Publisher publisher, ILogger<PublisherService> logger) : BackgroundService
{
	protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
		publisher.RunAsync(Publisher.SyncInterval, failure => logger.TryLog(failure), stoppingToken);
}

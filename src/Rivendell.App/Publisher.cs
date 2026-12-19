// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Threading.Channels;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// The one place that changes zones. It makes one change at a time, so two publishes can't overlap. A class and not a
/// function, because it holds the queue.
/// </summary>
/// <param name="deps">Effects to call.</param>
public sealed class Publisher(PublishDeps deps)
{
	/// <summary>
	/// How often to check that the files match the database, and to tell BIND again about changes it missed.
	/// </summary>
	public static readonly TimeSpan SyncInterval =
		TimeSpan.FromMinutes(1);

	private readonly Channel<Waiting> queue =
		Channel.CreateUnbounded<Waiting>(new() { SingleReader = true });

	/// <summary>
	/// Queue a change, and wait until it has been published.
	/// </summary>
	/// <param name="request">The change.</param>
	/// <returns>
	/// As for <see cref="Publish.HandleAsync"/>, or a failure if the app is stopping. Changes to a zone that were
	/// published together all get the same result.
	/// </returns>
	public Task<Result<Published>> PublishAsync(PublishRequest request)
	{
		var waiting = new Waiting(request, new(TaskCreationOptions.RunContinuationsAsynchronously));
		return queue.Writer.TryWrite(waiting)
			? waiting.Done.Task
			: Stopping().AsTask<Published>();
	}

	/// <summary>
	/// Publish changes until cancelled. Call this once.
	/// </summary>
	/// <param name="syncInterval">How often to run <see cref="Sync"/>, which also runs at the start.</param>
	/// <param name="log">Called with each failure that nobody is waiting to be told about.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>A task that ends when cancelled, after failing every change still in the queue.</returns>
	public async Task RunAsync(TimeSpan syncInterval, Action<Failure> log, CancellationToken ct)
	{
		using var timer = new PeriodicTimer(syncInterval);
		try
		{
			await Sync.RunAsync(deps, Log, ct);

			var ready = queue.Reader.WaitToReadAsync(ct).AsTask();
			var tick = timer.WaitForNextTickAsync(ct).AsTask();
			while (!ct.IsCancellationRequested)
			{
				await Task.WhenAny(ready, tick);
				if (ready.IsCompletedSuccessfully)
				{
					await PublishWaitingAsync(Log, ct);
					ready = queue.Reader.WaitToReadAsync(ct).AsTask();
				}

				if (tick.IsCompletedSuccessfully)
				{
					await Sync.RunAsync(deps, Log, ct);
					tick = timer.WaitForNextTickAsync(ct).AsTask();
				}
			}
		}
		finally
		{
			queue.Writer.Complete();
			while (queue.Reader.TryRead(out var waiting))
			{
				waiting.Done.SetResult(Stopping());
			}
		}

		// work cut short by stopping is not worth a warning: the sync at the next start finishes it
		void Log(Failure failure)
		{
			if (!ct.IsCancellationRequested)
			{
				log(failure);
			}
		}
	}

	/// <summary>
	/// Combine home IP updates for the same zone. A different kind of change ends the run, so nothing moves from one
	/// side of it to the other.
	/// </summary>
	/// <param name="requests">The changes, in order.</param>
	/// <returns>The changes to make, in order, each with the positions of those it combines.</returns>
	internal static ImmutableArray<(PublishRequest Request, ImmutableArray<int> From)> Combine(
		IEnumerable<PublishRequest> requests)
	{
		var combined = new List<(PublishRequest Request, ImmutableArray<int> From)>();
		var open = new Dictionary<long, int>();
		foreach (var (i, request) in requests.Index())
		{
			if (request is not EditZone { Reason: PublishReason.Ddns } update)
			{
				open.Clear();
				combined.Add((request, [i]));
			}
			else if (open.TryGetValue(update.ZoneId, out var at) && combined[at].Request is EditZone first)
			{
				var both = first with { Apply = zone => first.Apply(zone).Bind(update.Apply) };
				combined[at] = (both, combined[at].From.Add(i));
			}
			else
			{
				open[update.ZoneId] = combined.Count;
				combined.Add((request, [i]));
			}
		}

		return [.. combined];
	}

	private async Task PublishWaitingAsync(Action<Failure> log, CancellationToken ct)
	{
		var waiting = new List<Waiting>();
		while (queue.Reader.TryRead(out var next))
		{
			waiting.Add(next);
		}

		foreach (var (request, from) in Combine(waiting.Select(x => x.Request)))
		{
			// catches anything thrown, so that everyone waiting always gets an answer
			var result = await R.TryAsync(() => Publish.HandleAsync(request, deps, ct)).BindAsync(x => x);
			if (result is Ok<Published>(var published))
			{
				published.NotReloaded.Inspect(log);
			}

			foreach (var i in from)
			{
				waiting[i].Done.SetResult(result);
			}
		}
	}

	private static Failure Stopping() =>
		R.Fail("Rivendell is stopping, so the change was not made").WithKind(FailureKind.Unavailable);

	private sealed record Waiting(PublishRequest Request, TaskCompletionSource<Result<Published>> Done);
}

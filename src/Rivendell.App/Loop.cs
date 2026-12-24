// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// Runs a check again and again while the app runs.
/// </summary>
internal static class Loop
{
	/// <summary>
	/// Run a check until cancelled, starting at once.
	/// </summary>
	/// <param name="check">The check.</param>
	/// <param name="interval">How long to wait between checks.</param>
	/// <param name="log">Called with the failure of a check, or with anything it threw.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>A task that ends when cancelled.</returns>
	internal static async Task RunAsync(
		Func<CancellationToken, Task<Result<bool>>> check,
		TimeSpan interval,
		Action<Failure> log,
		CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			// catches anything thrown, because an exception here would stop the whole app
			var result = await R.TryAsync(() => check(ct)).BindAsync(x => x);
			if (!ct.IsCancellationRequested)
			{
				result.InspectFailure(log);
			}

			await Task.WhenAny(Task.Delay(interval, ct)); // WhenAny, so that stopping doesn't throw
		}
	}
}

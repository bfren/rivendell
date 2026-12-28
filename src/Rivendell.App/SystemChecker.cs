// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using Rivendell.Bind;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// The last time the relay was asked for home's address.
/// </summary>
/// <param name="Endpoints">What it answered.</param>
/// <param name="At">When it answered, or failed to.</param>
public sealed record RelayAnswer(Result<string> Endpoints, DateTimeOffset At);

/// <summary>
/// What was last found about the parts that every zone depends on. Each is <c>None</c> until it has been checked.
/// </summary>
/// <param name="Relay">The last time the relay was asked for home's address.</param>
/// <param name="LastAnswered">When the relay last answered since the app started.</param>
/// <param name="RemoteVersion">The remote's version, which is <c>None</c> in itself if it is too old to say.</param>
/// <param name="Secondaries">
/// The addresses that the relay lets in, which are <c>None</c> in themselves if it is too old to say.
/// </param>
/// <param name="Bind">What BIND says about itself.</param>
/// <param name="At">When all but the relay's answer about home's address were last checked.</param>
public sealed record SystemFound(
	Maybe<RelayAnswer> Relay,
	Maybe<DateTimeOffset> LastAnswered,
	Maybe<Result<Maybe<string>>> RemoteVersion,
	Maybe<Result<Maybe<ImmutableArray<IPAddress>>>> Secondaries,
	Maybe<Result<BindStatus>> Bind,
	Maybe<DateTimeOffset> At)
{
	/// <summary>
	/// What is known before the first check.
	/// </summary>
	public static readonly SystemFound Nothing =
		new(M.None, M.None, M.None, M.None, M.None, M.None);
}

/// <summary>
/// Effects that <see cref="SystemChecker"/> needs.
/// </summary>
/// <param name="Endpoints">Asks the relay where home's tunnel comes from.</param>
/// <param name="RemoteVersion">Asks the relay which version it is.</param>
/// <param name="Secondaries">Asks the relay which addresses it lets in.</param>
/// <param name="Bind">Asks BIND whether it is running.</param>
/// <param name="Now">The time.</param>
public sealed record SystemCheckDeps(
	Func<CancellationToken, Task<Result<string>>> Endpoints,
	Func<CancellationToken, Task<Result<Maybe<string>>>> RemoteVersion,
	Func<CancellationToken, Task<Result<Maybe<ImmutableArray<IPAddress>>>>> Secondaries,
	Func<CancellationToken, Task<Result<BindStatus>>> Bind,
	Func<DateTimeOffset> Now);

/// <summary>
/// Checks the tunnel, the remote's version, the addresses that it lets in and BIND, so that the status page never waits
/// for them. A class and not a function, because it holds what it last found.
/// </summary>
/// <param name="deps">Effects to call.</param>
public sealed class SystemChecker(SystemCheckDeps deps)
{
	/// <summary>
	/// How often to check.
	/// </summary>
	public static readonly TimeSpan Interval =
		TimeSpan.FromMinutes(1);

	// replaced as a whole, so a page can read it during a check
	private SystemFound found =
		SystemFound.Nothing;

	/// <summary>
	/// Gets what was last found.
	/// </summary>
	public SystemFound Found =>
		Volatile.Read(ref found);

	/// <summary>
	/// Ask the relay where home's tunnel comes from, and remember whether it answered. <see cref="Ddns"/> asks this
	/// every minute, so nothing else has to test the tunnel.
	/// </summary>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>What the relay answered.</returns>
	public async Task<Result<string>> EndpointsAsync(CancellationToken ct)
	{
		var endpoints = await deps.Endpoints(ct);
		if (!ct.IsCancellationRequested) // or it failed only because it was stopped
		{
			var now = deps.Now();
			Update(x => x with
			{
				Relay = new RelayAnswer(endpoints, now),
				LastAnswered = HasAnswered(endpoints) ? now : x.LastAnswered,
			});
		}

		return endpoints;
	}

	/// <summary>
	/// Check the remote's version, the addresses that it lets in and BIND until cancelled, starting at once. Call this
	/// once.
	/// </summary>
	/// <param name="interval">How long to wait between checks.</param>
	/// <param name="log">Called with anything thrown. A failed check is kept, to be shown.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>A task that ends when cancelled.</returns>
	public async Task RunAsync(TimeSpan interval, Action<Failure> log, CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			// catches anything thrown, because an exception here would stop the whole app
			var result = await R.TryAsync(() => CheckAsync(ct));
			if (!ct.IsCancellationRequested)
			{
				result.InspectFailure(log);
			}

			await Task.WhenAny(Task.Delay(interval, ct)); // WhenAny, so that stopping doesn't throw
		}
	}

	/// <summary>
	/// Return whether the relay answered at all, even with an error, which it can do only if the tunnel is up.
	/// </summary>
	/// <typeparam name="T">What it was asked for.</typeparam>
	/// <param name="answer">What asking it returned.</param>
	/// <returns>Whether it answered.</returns>
	internal static bool HasAnswered<T>(Result<T> answer) =>
		answer is not Failure f || f.Kind != FailureKind.Unavailable;

	// at the same time, because each takes a few seconds if it doesn't answer
	private async Task<bool> CheckAsync(CancellationToken ct)
	{
		var version = deps.RemoteVersion(ct);
		var secondaries = deps.Secondaries(ct);
		var bind = deps.Bind(ct);
		await Task.WhenAll(version, secondaries, bind);
		if (!ct.IsCancellationRequested)
		{
			var (remote, letIn, home) = (await version, await secondaries, await bind);
			Update(x => x with
			{
				RemoteVersion = M.Wrap(remote),
				Secondaries = M.Wrap(letIn),
				Bind = M.Wrap(home),
				At = deps.Now(),
			});
		}

		return true;
	}

	// Ddns and the loop above both change it, so one must not undo what the other has just found
	private void Update(Func<SystemFound, SystemFound> change) =>
		ImmutableInterlocked.Update(ref found, change);
}

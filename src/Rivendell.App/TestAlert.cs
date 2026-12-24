// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Bind;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.App;

/// <summary>
/// A machine that sends alerts.
/// </summary>
/// <param name="Name">Which one it is.</param>
/// <param name="Place">The same, for the middle of a sentence.</param>
/// <param name="TestUrl">Where to post to for a test, or <c>None</c> if it can't send one.</param>
/// <param name="Pill">The mark for the test that was just asked for, or <c>None</c> if none was.</param>
/// <param name="Details">What came of the test, or why there can't be one, with a line for each part.</param>
public sealed record AlertRow(
	string Name,
	string Place,
	Maybe<string> TestUrl,
	Maybe<StatusPill> Pill,
	ImmutableArray<string> Details);

/// <summary>
/// Sends a test alert from home or from the remote. Each has settings of its own, so one can work and the other not.
/// </summary>
public static class TestAlert
{
	/// <summary>
	/// The argument that makes the app send a test alert and stop, for <c>./rv alerts test</c>.
	/// </summary>
	public const string Argument =
		"test-alert";

	/// <summary>
	/// What the alert from home says.
	/// </summary>
	internal const string Text =
		"Test alert from home";

	private const string Sent =
		"Sent. Check that it arrived.";

	private static readonly AlertRow Remote =
		new("Remote", "the remote", Links.TestRemote, M.None, []);

	/// <summary>
	/// Send a test alert from home, for <c>./rv alerts test</c>, which reads what this returns.
	/// </summary>
	/// <param name="send">Sends it, or <c>None</c> if there is nowhere to send alerts.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns><c>sent</c>, <c>unset</c> if there is nowhere to send alerts, or why it could not be sent.</returns>
	public static async Task<string> CommandAsync(
		Maybe<Func<CancellationToken, Task<Result<bool>>>> send,
		CancellationToken ct) =>
		send is Some<Func<CancellationToken, Task<Result<bool>>>>(var x)
			? (await x(ct)).Match(fOk: _ => "sent", fFail: f => f.ToString())
			: "unset";

	/// <summary>
	/// Send a test alert from home.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token, passed to each effect.</param>
	/// <returns>
	/// The status page, which says what came of the test, so the result is never a failure. If there is nowhere to send
	/// alerts, nothing is sent and the page says so.
	/// </returns>
	public static async Task<Result<StatusModel>> HomeAsync(StatusDeps deps, CancellationToken ct)
	{
		var home = deps.TestHome is Some<Func<CancellationToken, Task<Result<bool>>>>(var send)
			? Tested(Home(deps), await send(ct))
			: Home(deps);
		return await PageAsync(deps, [home, Remote], ct);
	}

	/// <summary>
	/// Ask the remote to send a test alert.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token, passed to each effect.</param>
	/// <returns>The status page, which says what came of the test, so the result is never a failure.</returns>
	public static async Task<Result<StatusModel>> RemoteAsync(StatusDeps deps, CancellationToken ct) =>
		await PageAsync(deps, [Home(deps), Tested(await deps.TestRemote(ct))], ct);

	/// <summary>
	/// Return home and the remote before either is tested.
	/// </summary>
	/// <param name="deps">Effects, of which none are called.</param>
	/// <returns>The rows, in that order.</returns>
	internal static ImmutableArray<AlertRow> Rows(StatusDeps deps) =>
		[Home(deps), Remote];

	private static AlertRow Home(StatusDeps deps) =>
		deps.TestHome is None
			? new("Home", "home", M.None, M.None, ["No alerts are set up at home. To add them, run ./rv alerts there."])
			: new("Home", "home", Links.TestHome, M.None, []);

	private static AlertRow Tested(AlertRow home, Result<bool> result) =>
		result.Match(
			fOk: _ => With(home, Mark.Same, Sent),
			fFail: f => With(home, Mark.NotServed, f.ToString()));

	private static AlertRow Tested(Result<RemoteTest> result) =>
		result.Match(
			fOk: x => x switch
			{
				RemoteTest.Sent => With(Remote, Mark.Same, Sent),
				RemoteTest.NotSetUp => With(
					Remote,
					Mark.Different,
					"No alerts are set up on the remote. To add them, run ./rv alerts there."),
				RemoteTest.TooSoon => With(
					Remote,
					Mark.Different,
					"Not sent, because the remote sends only one test a minute. Try again in a minute."),
				_ => With( // TooOld
					Remote,
					Mark.Different,
					"The remote's version is too old to be tested from here, but its alerts may work. Upgrade the remote."),
			},
			fFail: f => SystemChecker.HasAnswered<RemoteTest>(f)
				? With(Remote, Mark.NotServed, f.ToString())
				: With(
					Remote,
					Mark.NotServed,
					"The remote did not answer, so the tunnel may be down. To test its alerts, run ./rv alerts test there.",
					f.ToString()));

	private static AlertRow With(AlertRow row, Mark mark, params ImmutableArray<string> details) =>
		row with
		{
			Pill = StatusView.Pill("", mark) with { Meaning = mark == Mark.Same ? "sent" : "not sent" },
			Details = details,
		};

	private static Task<Result<StatusModel>> PageAsync(
		StatusDeps deps,
		ImmutableArray<AlertRow> alerts,
		CancellationToken ct) =>
		GetStatus.HandleAsync(deps, ct).MapAsync(x => x with { Alerts = alerts });
}

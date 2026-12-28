// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Rivendell.Bind;
using Rivendell.Data;
using Rivendell.Domain;
using Wrap;

namespace Rivendell.App;

/// <summary>
/// View model for the status page.
/// </summary>
/// <param name="Checked">When the remote and BIND were last checked.</param>
/// <param name="Rows">Each part between here and the providers, then Rivendell itself.</param>
/// <param name="Alerts">Home and the remote, each of which can send a test alert.</param>
/// <param name="Technical">What the app is built with.</param>
public sealed record StatusModel(
	string Checked,
	ImmutableArray<StatusRow> Rows,
	ImmutableArray<AlertRow> Alerts,
	TechnicalDetails Technical);

/// <summary>
/// What the app is built with, for the status page and the AOT check.
/// </summary>
/// <param name="Runtime">The .NET runtime.</param>
/// <param name="IsAot">Whether the app is running as Native AOT.</param>
/// <param name="Sqlite">The version of SQLite, or why it is not known.</param>
/// <param name="Dig">The version of <c>dig</c>, or why it is not known.</param>
public sealed record TechnicalDetails(string Runtime, bool IsAot, string Sqlite, string Dig);

/// <summary>
/// Effects the status handlers need, as plain functions — trivially faked in tests. Only the last two wait for the remote
/// or for ntfy, so that the page loads quickly when something is down.
/// </summary>
/// <param name="SqliteVersion">Returns the version of SQLite.</param>
/// <param name="DigVersion">Returns the version of <c>dig</c>.</param>
/// <param name="Found">Returns what <see cref="SystemChecker"/> last found.</param>
/// <param name="Home">Returns the last home address that was seen, if there is one.</param>
/// <param name="Zones">Loads every zone.</param>
/// <param name="Pending">Lists the zones BIND has not been told about.</param>
/// <param name="Seen">Returns what the last status check found about a zone, given its ID.</param>
/// <param name="Activity">Lists what happened, newest first, given how many to skip and to return.</param>
/// <param name="Started">When the app started.</param>
/// <param name="Now">The time.</param>
/// <param name="TestHome">Sends a test alert from home, or <c>None</c> if there is nowhere to send alerts.</param>
/// <param name="TestRemote">Asks the remote to send a test alert.</param>
public sealed record StatusDeps(
	Func<CancellationToken, Task<Result<string>>> SqliteVersion,
	Func<CancellationToken, Task<Result<string>>> DigVersion,
	Func<SystemFound> Found,
	Func<CancellationToken, Task<Result<Maybe<HomeSeen>>>> Home,
	Func<CancellationToken, Task<Result<ImmutableArray<Zone>>>> Zones,
	Func<CancellationToken, Task<Result<ImmutableArray<DomainName>>>> Pending,
	Func<long, Maybe<Observation>> Seen,
	Func<long, int, CancellationToken, Task<Result<ImmutableArray<ActivityEntry>>>> Activity,
	DateTimeOffset Started,
	Func<DateTimeOffset> Now,
	Maybe<Func<CancellationToken, Task<Result<bool>>>> TestHome,
	Func<CancellationToken, Task<Result<RemoteTest>>> TestRemote);

/// <summary>
/// Status page / AOT check handlers. A handler is a plain function: typed input and dependencies
/// in, <see cref="Result{T}"/> out — no host types.
/// </summary>
public static class GetStatus
{
	/// <summary>
	/// Return what the status page shows: whether everything between here and the providers is working.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token, passed to each effect.</param>
	/// <returns>The view model. Anything that failed is described in its row, so the result is never a failure.</returns>
	public static async Task<Result<StatusModel>> HandleAsync(StatusDeps deps, CancellationToken ct)
	{
		var found = deps.Found();
		var home = await deps.Home(ct);
		var zones = await deps.Zones(ct);
		var pending = await deps.Pending(ct);
		var now = deps.Now();

		return new StatusModel(
			StatusView.CheckedAt(found.At),
			[
				SystemView.Rivendell(AppVersion.Current, deps.Started, now),
				SystemView.Remote(found, AppVersion.Current),
				SystemView.Bind(found),
				SystemView.Tunnel(found, home),
				SystemView.HomeAddress(found, home, now),
				SystemView.LetIn(found, zones),
				SystemView.Zones(zones, pending, deps.Seen),
			],
			TestAlert.Rows(deps),
			await TechnicalAsync(deps, ct));
	}

	/// <summary>
	/// Return what the app is built with.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token, passed to each effect.</param>
	/// <returns>The details. A version that could not be found is described in them.</returns>
	private static async Task<TechnicalDetails> TechnicalAsync(StatusDeps deps, CancellationToken ct) =>
		new(
			Runtime: RuntimeInformation.FrameworkDescription,
			IsAot: !RuntimeFeature.IsDynamicCodeSupported,
			Sqlite: Describe(await deps.SqliteVersion(ct)),
			Dig: Describe(await deps.DigVersion(ct)));

	private static string Describe(Result<string> result) =>
		result.UnwrapOrElse(f => "unavailable: " + f.ToString());
}

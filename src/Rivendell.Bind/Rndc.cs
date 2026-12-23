// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Bind;

/// <summary>
/// Runs a tool: its name, its arguments and a cancellation token. The app uses <see cref="Proc.RunAsync"/>.
/// </summary>
/// <param name="tool">The tool, such as <c>rndc</c>.</param>
/// <param name="args">Its arguments.</param>
/// <param name="ct">Cancellation token.</param>
/// <returns>The output, whatever the exit code, or a failure if the tool could not be run.</returns>
public delegate Task<Result<ProcessOutput>> RunTool(string tool, IReadOnlyList<string> args, CancellationToken ct);

/// <summary>
/// Controls BIND with <c>rndc</c>, which finds the server and its key in its own default files.
/// </summary>
public static class Rndc
{
	/// <summary>
	/// Make BIND read its configuration again. It loads zones that are new and drops those that have gone, but does
	/// not read the files of the others.
	/// </summary>
	/// <param name="run">Runs the tool.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>True, or a failure if BIND can't be reached or refuses the configuration.</returns>
	public static Task<Result<bool>> ReconfigAsync(RunTool run, CancellationToken ct) =>
		RunAsync(run, ["reconfig"], ct);

	/// <summary>
	/// Make BIND read a zone's file again.
	/// </summary>
	/// <remarks>
	/// BIND only queues the work, so this succeeds even if BIND then refuses the file. Check files with
	/// <see cref="ZoneFiles.PutZoneAsync"/> first.
	/// </remarks>
	/// <param name="run">Runs the tool.</param>
	/// <param name="zone">The zone name.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>True, or a failure if BIND can't be reached or doesn't know the zone.</returns>
	public static Task<Result<bool>> ReloadAsync(RunTool run, DomainName zone, CancellationToken ct) =>
		RunAsync(run, ["reload", zone.Value.TrimEnd('.')], ct);

	/// <summary>
	/// Make BIND tell a zone's providers its serial, so that one that has missed a change copies the zone.
	/// </summary>
	/// <param name="run">Runs the tool.</param>
	/// <param name="zone">The zone name.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>True, or a failure if BIND can't be reached or doesn't know the zone.</returns>
	public static Task<Result<bool>> NotifyAsync(RunTool run, DomainName zone, CancellationToken ct) =>
		RunAsync(run, ["notify", zone.Value.TrimEnd('.')], ct);

	private static Task<Result<bool>> RunAsync(RunTool run, IReadOnlyList<string> args, CancellationToken ct) =>
		run("rndc", args, ct)
			.BindAsync(output => output.MustSucceed("rndc"))
			.MapFailureAsync(f => f.WithKind(FailureKind.Unavailable));
}

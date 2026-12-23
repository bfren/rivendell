// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Globalization;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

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
/// What BIND says about itself.
/// </summary>
/// <param name="Version">Its version, such as <c>9.20.30</c>.</param>
/// <param name="Started">When it started.</param>
public sealed record BindStatus(string Version, DateTimeOffset Started);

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

	/// <summary>
	/// Ask BIND whether it is running.
	/// </summary>
	/// <param name="run">Runs the tool.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// Its version and when it started, or a failure, which is <see cref="FailureKind.Unavailable"/> only if BIND doesn't
	/// answer: not if the tool can't be run or has the wrong key, or its output can't be read.
	/// </returns>
	public static Task<Result<BindStatus>> StatusAsync(RunTool run, CancellationToken ct) =>
		run("rndc", ["-t", "5", "status"], ct) // it waits a minute by default, if BIND has hung
			.BindAsync(output => output.MustSucceed("rndc")
				.MapFailure(f => f.WithKind(DidNotAnswer(output) ? FailureKind.Unavailable : FailureKind.Unexpected))
				.Bind(_ => ReadStatus(output.StdOut)));

	/// <summary>
	/// Ask BIND for the serial of the file it has loaded for a zone. It is the one in the file, even if BIND signs the
	/// zone and serves a higher one, so it shows that BIND refused a later file when the served serial can't.
	/// </summary>
	/// <param name="run">Runs the tool.</param>
	/// <param name="zone">The zone name.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The serial, or <c>None</c> if BIND doesn't have the zone or couldn't load it, or a failure if BIND can't be asked
	/// or its answer can't be read.
	/// </returns>
	public static Task<Result<Maybe<uint>>> LoadedSerialAsync(RunTool run, DomainName zone, CancellationToken ct) =>
		run("rndc", ["-t", "5", "zonestatus", zone.Value.TrimEnd('.')], ct)
			.BindAsync(output => IsNotLoaded(output)
				? R.Wrap<Maybe<uint>>(M.None)
				: output.MustSucceed("rndc").Bind(_ => ReadSerial(output.StdOut)));

	private static bool IsNotLoaded(ProcessOutput output) =>
		output.StdErr.Contains("'zonestatus' failed: zone not loaded", StringComparison.Ordinal)
		|| output.StdErr.Contains("'zonestatus' failed: not found", StringComparison.Ordinal);

	private static Result<Maybe<uint>> ReadSerial(string output) =>
		Field(output, "serial: ")
			.Bind(x => M.Parse<uint>(x, CultureInfo.InvariantCulture))
			.ToResult(() => R
				.Fail("BIND answered, but the zone's serial could not be read")
				.WithKind(FailureKind.Unexpected))
			.Map(x => M.Wrap(x));

	// the exit code is the same for a missing or wrong key, when BIND may well be running
	private static bool DidNotAnswer(ProcessOutput output) =>
		output.StdErr.Contains("connect failed", StringComparison.Ordinal)
		|| output.StdErr.Contains("timed out", StringComparison.Ordinal);

	private static Result<BindStatus> ReadStatus(string output)
	{
		var status =
			from version in Field(output, "version: BIND ")
			from boot in Field(output, "boot time: ")
			from started in M.Parse<DateTimeOffset>(boot, CultureInfo.InvariantCulture)
			select new BindStatus(version.Split(' ')[0], started);
		return status.ToResult(() => R
			.Fail("BIND is running, but what it says about itself could not be read")
			.WithKind(FailureKind.Unexpected));
	}

	private static Maybe<string> Field(string output, string label) =>
		output.Split('\n', StringSplitOptions.TrimEntries)
			.FirstOrNone(x => x.StartsWith(label, StringComparison.Ordinal))
			.Map(x => x[label.Length..]);

	private static Task<Result<bool>> RunAsync(RunTool run, IReadOnlyList<string> args, CancellationToken ct) =>
		run("rndc", args, ct)
			.BindAsync(output => output.MustSucceed("rndc"))
			.MapFailureAsync(f => f.WithKind(FailureKind.Unavailable));
}

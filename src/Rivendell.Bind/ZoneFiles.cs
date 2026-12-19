// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Domain;
using Wrap;
using Wrap.Linq;

namespace Rivendell.Bind;

/// <summary>
/// A file that has been put in place, and can be put back.
/// </summary>
/// <param name="Path">The file.</param>
/// <param name="HadPrevious">Whether it replaced another, which is kept beside it with <c>.prev</c> added.</param>
public sealed record Swap(string Path, bool HadPrevious);

/// <summary>
/// What <c>named-checkzone</c> said about a zone file.
/// </summary>
/// <param name="Passed">Whether BIND would load it.</param>
/// <param name="Output">Everything the tool printed.</param>
public sealed record ZoneCheck(bool Passed, string Output);

/// <summary>
/// Checks the files BIND reads and puts them in place.
/// </summary>
public static class ZoneFiles
{
	// what the app and BIND write for one zone: BIND adds the signed copy and the journals
	private static readonly ImmutableArray<string> ZoneSuffixes =
		["", ".tmp", ".prev", ".signed", ".signed.jnl", ".jbk", ".jnl"];

	/// <summary>
	/// Check whether a file holds exactly the given text.
	/// </summary>
	/// <param name="path">The file.</param>
	/// <param name="text">The text.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>True if it does, false if not or there is no file, or a failure if it can't be read.</returns>
	public static Task<Result<bool>> IsCurrentAsync(string path, string text, CancellationToken ct) =>
		R.TryAsync(async () => File.Exists(path) && await File.ReadAllTextAsync(path, ct) == text);

	/// <summary>
	/// Check a zone file with <c>named-checkzone</c>, then put it in place.
	/// </summary>
	/// <param name="paths">Where the files are.</param>
	/// <param name="run">Runs the tool.</param>
	/// <param name="zone">The zone name.</param>
	/// <param name="text">The zone file.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// What was done, for <see cref="Undo"/>, or a failure if the file was refused, holding what the tool said, or
	/// could not be written. After a failure, the file in place has not changed.
	/// </returns>
	public static Task<Result<Swap>> PutZoneAsync(
		BindPaths paths,
		RunTool run,
		DomainName zone,
		string text,
		CancellationToken ct)
	{
		var path = paths.ZonePath(zone);

		return
			from temp in WriteAsync(path + ".tmp", text, ct)
			from output in RunCheckZoneAsync(run, zone, temp, ct)
			from passed in output.MustSucceed("named-checkzone")
			from swap in R.Try(() => Replace(path, temp))
			select swap;
	}

	/// <summary>
	/// Check a zone file with <c>named-checkzone</c>, and change nothing.
	/// </summary>
	/// <param name="paths">Where to write a temporary file, which is deleted again.</param>
	/// <param name="run">Runs the tool.</param>
	/// <param name="zone">The zone name.</param>
	/// <param name="text">The zone file.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// What the tool said, whether or not it refused the file, or a failure if it could not be run or the temporary
	/// file could not be written.
	/// </returns>
	public static async Task<Result<ZoneCheck>> CheckZoneAsync(
		BindPaths paths,
		RunTool run,
		DomainName zone,
		string text,
		CancellationToken ct)
	{
		// a name of its own, because a publish or another check of the same zone can run at the same time
		var path = $"{paths.ZonePath(zone)}.{Guid.NewGuid():N}.check";
		try
		{
			return await (
				from temp in WriteAsync(path, text, ct)
				from output in RunCheckZoneAsync(run, zone, temp, ct)
				select new ZoneCheck(
					output.ExitCode == 0,
					(output.StdOut + output.StdErr).Trim().Replace(temp, "zone file", StringComparison.Ordinal)));
		}
		finally
		{
			// ignored: a file left behind does no harm, and there may be no folder to delete it from
			_ = R.Try(() =>
			{
				File.Delete(path);
				return true;
			});
		}
	}

	/// <summary>
	/// Render <c>zones.conf</c>, check it with <c>named-checkconf</c>, then put it in place.
	/// </summary>
	/// <param name="paths">Where the files are.</param>
	/// <param name="run">Runs the tool.</param>
	/// <param name="zones">Every zone.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>As for <see cref="PutZoneAsync"/>.</returns>
	public static Task<Result<Swap>> PutConfAsync(
		BindPaths paths,
		RunTool run,
		ImmutableArray<Zone> zones,
		CancellationToken ct)
	{
		var path = paths.ConfPath;

		return
			from temp in WriteAsync(path + ".tmp", ZonesConf.Render(zones, paths), ct)
			from check in WriteAsync(path + ".check", ZonesConf.RenderCheck(zones, temp), ct)
			from output in run("named-checkconf", [check], ct)
			from passed in output.MustSucceed("named-checkconf")
			from swap in R.Try(() => Replace(path, temp))
			select swap;
	}

	/// <summary>
	/// Put the previous file back, or delete the new one if it replaced nothing.
	/// </summary>
	/// <param name="swap">What to undo. It must be the last swap of that file.</param>
	/// <returns>True, or a failure if the file can't be moved or deleted.</returns>
	public static Result<bool> Undo(Swap swap) =>
		R.Try(() =>
		{
			if (swap.HadPrevious)
			{
				File.Move(swap.Path + ".prev", swap.Path, overwrite: true);
			}
			else
			{
				File.Delete(swap.Path);
			}

			return true;
		});

	/// <summary>
	/// Delete a zone's file, and those that BIND made from it. Call it once BIND has dropped the zone.
	/// </summary>
	/// <param name="paths">Where the files are.</param>
	/// <param name="zone">The zone name.</param>
	/// <returns>True, even if there were no files, or a failure if one can't be deleted.</returns>
	public static Result<bool> RemoveZone(BindPaths paths, DomainName zone) =>
		R.Try(() =>
		{
			foreach (var suffix in ZoneSuffixes)
			{
				File.Delete(paths.ZonePath(zone) + suffix);
			}

			return true;
		});

	/// <summary>
	/// Turn a tool's non-zero exit code into a failure.
	/// </summary>
	/// <param name="output">The output.</param>
	/// <param name="tool">The tool.</param>
	/// <returns>True, or a failure holding everything the tool printed.</returns>
	internal static Result<bool> MustSucceed(this ProcessOutput output, string tool) =>
		output.ExitCode == 0
			? true
			: R.Fail("{Tool} failed: {Output}", tool, (output.StdOut + output.StdErr).Trim())
				.WithKind(FailureKind.Invalid);

	// -k fail: named refuses to load a bad host name, but without this the tool only warns about it
	// -i local: the default, full, looks up names outside the zone, so a check would need the network (#11)
	private static Task<Result<ProcessOutput>> RunCheckZoneAsync(
		RunTool run,
		DomainName zone,
		string path,
		CancellationToken ct) =>
		run("named-checkzone", ["-k", "fail", "-i", "local", zone.Value, path], ct);

	private static Task<Result<string>> WriteAsync(string path, string text, CancellationToken ct) =>
		R.TryAsync(async () =>
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
			await File.WriteAllTextAsync(path, text, ct);
			return path;
		});

	// copies the old file and then renames over it, so there is never a moment with no file for BIND to read
	private static Swap Replace(string path, string temp)
	{
		var hadPrevious = File.Exists(path);
		if (hadPrevious)
		{
			File.Copy(path, path + ".prev", overwrite: true);
		}

		File.Move(temp, path, overwrite: true);
		return new(path, hadPrevious);
	}
}

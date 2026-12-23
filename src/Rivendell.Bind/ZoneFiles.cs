// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.Bind;

/// <summary>
/// A file that has been put in place, and can be put back.
/// </summary>
/// <param name="Path">The file.</param>
/// <param name="HadPrevious">Whether it replaced another, which is kept beside it with <c>.prev</c> added until the change is saved.</param>
public sealed record Swap(string Path, bool HadPrevious);

/// <summary>
/// What <c>named-checkzone</c> said about a zone file.
/// </summary>
/// <param name="Passed">Whether BIND would load it.</param>
/// <param name="Output">Everything the tool printed.</param>
public sealed record ZoneCheck(bool Passed, string Output);

/// <summary>
/// What <c>named-compilezone</c> made of a zone file.
/// </summary>
/// <param name="Passed">Whether it could read the file.</param>
/// <param name="Text">The zone with one full record on each line, or an empty string if it couldn't.</param>
/// <param name="Messages">What it said about the file. After a failure, they say why.</param>
public sealed record CompiledZone(bool Passed, string Text, ImmutableArray<string> Messages);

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
			from temp in WriteZoneAsync(path + ".tmp", text, ct)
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
	public static Task<Result<ZoneCheck>> CheckZoneAsync(
		BindPaths paths,
		RunTool run,
		DomainName zone,
		string text,
		CancellationToken ct) =>
		WithTempAsync(
			paths,
			zone,
			text,
			temp =>
				from output in RunCheckZoneAsync(run, zone, temp, ct)
				select new ZoneCheck(
					output.ExitCode == 0,
					(output.StdOut + output.StdErr).Trim().Replace(temp, "zone file", StringComparison.Ordinal)),
			ct);

	/// <summary>
	/// Put the zone file of another server into a standard form with <c>named-compilezone</c>.
	/// </summary>
	/// <param name="paths">Where to write a temporary file, which is deleted again.</param>
	/// <param name="run">Runs the tool.</param>
	/// <param name="zone">The zone name.</param>
	/// <param name="text">The zone file, or the output of an AXFR.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// What the tool made of it, whether or not it could read it, or a failure if the tool could not be run or the
	/// temporary file could not be written. A file with <c>$INCLUDE</c> or <c>$GENERATE</c> anywhere in it is not
	/// given to the tool, and has not passed.
	/// </returns>
	public static Task<Result<CompiledZone>> CompileZoneAsync(
		BindPaths paths,
		RunTool run,
		DomainName zone,
		string text,
		CancellationToken ct)
	{
		// $INCLUDE shows parts of any file that the app can read, and one $GENERATE can make millions of records. BIND
		// also accepts them in quotes and after a bracket, so look for them anywhere
		foreach (var directive in (string[])["$INCLUDE", "$GENERATE"])
		{
			if (text.Contains(directive, StringComparison.OrdinalIgnoreCase))
			{
				return R.Wrap(new CompiledZone(false, "", [directive + " can't be used here"])).AsTask();
			}
		}

		// -k ignore: ZoneRules checks the host names, and says which record is wrong
		// -i none: the default, full, looks up names outside the zone
		// --: a zone's name can start with a hyphen
		return WithTempAsync(
			paths,
			zone,
			text + "\n", // or the tool may say that the file does not end with one
			temp =>
				from output in run(
					"named-compilezone",
					["-k", "ignore", "-i", "none", "-s", "full", "-o", "-", "--", zone.Value, temp],
					ct)
				let passed = output.ExitCode == 0
				select new CompiledZone(
					passed,
					passed ? output.StdOut : "",
					[
						.. output.StdErr
							.Replace(temp + ":", "line ", StringComparison.Ordinal)
							.Replace(temp, "zone file", StringComparison.Ordinal)
							.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
							.Where(x => x != "OK" && !x.Contains(": loaded serial ", StringComparison.Ordinal)),
					]),
			ct);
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
			from temp in WriteSecretAsync(path + ".tmp", ZonesConf.Render(zones, paths), ct)
			from check in WriteAsync(path + ".check", ZonesConf.RenderCheck(temp), ct)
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
	/// Delete the previous file, once the change can no longer be undone. The one of <c>zones.conf</c> can hold a key
	/// that was removed because it leaked.
	/// </summary>
	/// <param name="swap">What was done.</param>
	/// <returns>True, even if there was no previous file, or a failure if it can't be deleted.</returns>
	public static Result<bool> Discard(Swap swap) =>
		R.Try(() =>
		{
			File.Delete(swap.Path + ".prev");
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

	// gives a function the path of a file that holds the text, then deletes it
	private static async Task<Result<T>> WithTempAsync<T>(
		BindPaths paths,
		DomainName zone,
		string text,
		Func<string, Task<Result<T>>> f,
		CancellationToken ct)
	{
		// a name of its own, because a publish or another check of the same zone can run at the same time
		var path = $"{paths.ZonePath(zone)}.{Guid.NewGuid():N}.check";
		try
		{
			return await WriteZoneAsync(path, text, ct).BindAsync(f);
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

	private static Task<Result<string>> WriteZoneAsync(string path, string text, CancellationToken ct) =>
		R.Try(() => CreateSharedFolder(Path.GetDirectoryName(path) ?? "."))
			.BindAsync(_ => WriteAsync(path, text, ct));

	// BIND runs as another user in the app's group, and writes its signed copies, journals (#28) and log (#76) in folders
	// made here. The shared folder above them is left alone, so BIND can't replace zones.conf. A folder that is already
	// there keeps its mode, because its owner may not be the app
	internal static bool CreateSharedFolder(string folder)
	{
		if (Directory.Exists(folder))
		{
			return false;
		}

		Directory.CreateDirectory(folder);
		LetGroupWrite(folder);
		return true;
	}

	internal static void LetGroupWrite(string folder)
	{
		if (!OperatingSystem.IsWindows())
		{
			// not given to CreateDirectory, because the umask would take the group's write permission away again
			File.SetUnixFileMode(
				folder,
				UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
				UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
				UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
		}
	}

	private static Task<Result<string>> WriteAsync(string path, string text, CancellationToken ct) =>
		R.TryAsync(async () =>
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
			await File.WriteAllTextAsync(path, text, ct);
			return path;
		});

	// the file has the keys in it, and BIND runs in the app's group, so nobody else can read it (#69)
	private static Task<Result<string>> WriteSecretAsync(string path, string text, CancellationToken ct) =>
		R.TryAsync(async () =>
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
			File.Delete(path); // only a new file gets the mode
			var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
			if (!OperatingSystem.IsWindows())
			{
				options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
			}

			await using var writer = new StreamWriter(path, options);
			await writer.WriteAsync(text.AsMemory(), ct);
			return path;
		});

	// copies the old file and then renames over it, so there is never a moment with no file for BIND to read
	private static Swap Replace(string path, string temp)
	{
		var hadPrevious = File.Exists(path);
		if (hadPrevious)
		{
			File.Delete(path + ".prev"); // or the copy could keep the mode of one that anyone can read
			File.Copy(path, path + ".prev");
		}

		File.Move(temp, path, overwrite: true);
		return new(path, hadPrevious);
	}
}

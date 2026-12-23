// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Text;
using Rivendell.Domain;
using Wrap;

namespace Rivendell.Bind;

/// <summary>
/// The log that BIND shares with the app (#76).
/// </summary>
public static class TransferLogFile
{
	/// <summary>
	/// Create the folder that BIND writes the log in. BIND doesn't start if it is missing.
	/// </summary>
	/// <param name="paths">Where the files are.</param>
	/// <returns>True, or false if it was already there, or a failure if it can't be created.</returns>
	public static Result<bool> CreateFolder(BindPaths paths) =>
		R.Try(() => ZoneFiles.CreateSharedFolder(Path.GetDirectoryName(paths.LogPath) ?? "."));

	/// <summary>
	/// Read the log, and the one before it if BIND has started a new one.
	/// </summary>
	/// <param name="paths">Where the files are.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// What it says about providers, oldest first, or nothing if there is no log, or a failure if it can't be read.
	/// </returns>
	public static Task<Result<ImmutableArray<TransferEntry>>> ReadAsync(BindPaths paths, CancellationToken ct) =>
		R.TryAsync(async () =>
		{
			var text = new StringBuilder();
			foreach (var path in (string[])[paths.LogPath + ".0", paths.LogPath])
			{
				if (File.Exists(path))
				{
					text.Append(await File.ReadAllTextAsync(path, ct)).Append('\n');
				}
			}

			return TransferLog.Parse(text.ToString());
		});
}

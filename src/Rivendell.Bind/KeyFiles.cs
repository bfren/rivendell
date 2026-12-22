// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Bind;

/// <summary>
/// Reads the files that TSIG keys were kept in before Rivendell made them itself (#69).
/// </summary>
public static partial class KeyFiles
{
	/// <summary>
	/// Return every hmac-sha256 key in a folder's <c>*.key</c> files, as <c>tsig-keygen</c> writes them.
	/// </summary>
	/// <param name="folder">The folder.</param>
	/// <param name="log">Called for each file that can't be read. The others are read all the same.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The names and secrets, or none if there is no such folder, or a failure if the folder can't be read.
	/// </returns>
	public static Task<Result<ImmutableArray<(string Name, string Secret)>>> ReadAsync(
		string folder,
		Action<Failure> log,
		CancellationToken ct) =>
		R.TryAsync(async () =>
		{
			var keys = ImmutableArray.CreateBuilder<(string, string)>();
			foreach (var file in Directory.Exists(folder) ? Directory.GetFiles(folder, "*.key") : [])
			{
				(await R.TryAsync(() => File.ReadAllTextAsync(file, ct)))
					.InspectFailure(log)
					.Inspect(text => keys.AddRange(
						Key().Matches(text).Select(x => (x.Groups["name"].Value, x.Groups["secret"].Value))));
			}

			return keys.ToImmutable();
		});

	[GeneratedRegex("""key\s+"(?<name>[^"]+)"\s*\{\s*algorithm\s+hmac-sha256;\s*secret\s+"(?<secret>[A-Za-z0-9+/=]+)";""")]
	private static partial Regex Key();
}

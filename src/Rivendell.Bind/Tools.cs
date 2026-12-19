// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Wrap;
using Wrap.Extensions;

namespace Rivendell.Bind;

/// <summary>
/// BIND tool versions — used by the status page and the AOT check.
/// </summary>
public static class Tools
{
	/// <summary>
	/// Version line from <c>dig -v</c> (which prints it on stderr).
	/// </summary>
	public static async Task<Result<string>> DigVersionAsync(CancellationToken ct) =>
		(await Proc.RunAsync("dig", ["-v"], ct)).Map(FirstLine);

	private static string FirstLine(ProcessOutput output)
	{
		var text = string.IsNullOrWhiteSpace(output.StdOut) ? output.StdErr : output.StdOut;
		return text.Trim().Split('\n', 2)[0].Trim();
	}
}

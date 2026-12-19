using System.ComponentModel;
using System.Diagnostics;
using Wrap;

namespace Rivendell.Bind;

/// <summary>
/// Output of a finished process.
/// </summary>
public sealed record ProcessOutput(int ExitCode, string StdOut, string StdErr);

/// <summary>
/// Runs external tools (named-checkzone, rndc, dig).
/// </summary>
public static class Proc
{
    /// <summary>
    /// Runs <paramref name="fileName"/> with <paramref name="args"/>, capturing stdout and stderr.
    /// Both streams are drained concurrently so a chatty process can't deadlock on a full pipe.
    /// </summary>
    public static async Task<Result<ProcessOutput>> RunAsync(
        string fileName, IReadOnlyList<string> args, CancellationToken ct)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                return R.Fail("Process did not start: " + fileName);
            }

            var stdOut = process.StandardOutput.ReadToEndAsync(ct);
            var stdErr = process.StandardError.ReadToEndAsync(ct);
            await Task.WhenAll(stdOut, stdErr, process.WaitForExitAsync(ct));

            return new ProcessOutput(process.ExitCode, await stdOut, await stdErr);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return R.Fail("Could not run " + fileName + ": " + e.Message);
        }
    }
}

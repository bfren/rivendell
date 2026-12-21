// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Diagnostics;
using System.Globalization;

namespace Rivendell.Bind.Tests;

/// <summary>
/// Running real programs, but only those that every machine has.
/// </summary>
public sealed class ProcTests : IDisposable
{
	private readonly DirectoryInfo folder =
		Directory.CreateTempSubdirectory("rivendell-tests-");

	private static CancellationToken Ct =>
		TestContext.Current.CancellationToken;

	// a tool that outlives the call still has its files open, and Windows won't let them be deleted
	[Fact]
	public async Task The_Program_Has_Ended_When_A_Cancelled_Run_Returns()
	{
		// Arrange: a program that writes its process ID to a file, then waits for much longer than the test
		var file = Path.Combine(folder.FullName, "pid");
		var script = OperatingSystem.IsWindows()
			? $"Set-Content '{file}.tmp' $PID; Move-Item '{file}.tmp' '{file}'; Start-Sleep 60"
			: $"echo $$ > '{file}.tmp'; mv '{file}.tmp' '{file}'; exec sleep 60";
		var (program, args) = OperatingSystem.IsWindows()
			? ("powershell", (string[])["-NoProfile", "-Command", script])
			: ("sh", ["-c", script]);
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
		var run = Proc.RunAsync(program, args, stop.Token);
		while (!File.Exists(file) && !run.IsCompleted)
		{
			await Task.Delay(10, Ct);
		}

		var id = int.Parse(await File.ReadAllTextAsync(file, Ct), CultureInfo.InvariantCulture);

		// Act
		await stop.CancelAsync();
		var result = await run;

		// Assert
		result.AssertFailure();
		Assert.Throws<ArgumentException>(() => Process.GetProcessById(id)); // there is no such process
	}

	public void Dispose() =>
		folder.Delete(recursive: true);
}

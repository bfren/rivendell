// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Domain;

namespace Rivendell.Bind.Tests;

/// <summary>
/// The log that BIND shares with the app (#76).
/// </summary>
public sealed class TransferLogFileTests : IDisposable
{
	private readonly DirectoryInfo folder =
		Directory.CreateTempSubdirectory("rivendell-tests-");

	private BindPaths Paths =>
		new(Path.Combine(folder.FullName, "bind"));

	private static CancellationToken Ct =>
		TestContext.Current.CancellationToken;

	// BIND runs as another user in the app's group, and doesn't start if it can't write its log
	[Fact]
	public void The_Folder_Can_Be_Written_By_The_Group()
	{
		// Act
		var made = TransferLogFile.CreateFolder(Paths).AssertOk();
		var again = TransferLogFile.CreateFolder(Paths).AssertOk();

		// Assert
		Assert.Equal((true, false), (made, again));
		var log = Path.Combine(Paths.Directory, "log");
		Assert.True(Directory.Exists(log));
		if (!OperatingSystem.IsWindows())
		{
			Assert.True(File.GetUnixFileMode(log).HasFlag(UnixFileMode.GroupWrite));
		}
	}

	[Fact]
	public async Task No_Log_Is_Not_A_Failure() =>
		Assert.Empty((await TransferLogFile.ReadAsync(Paths, Ct)).AssertOk());

	[Fact]
	public async Task The_Log_Before_This_One_Comes_First()
	{
		// Arrange
		TransferLogFile.CreateFolder(Paths).AssertOk();
		await File.WriteAllTextAsync(Paths.LogPath, Line("new"), Ct);
		await File.WriteAllTextAsync(Paths.LogPath + ".0", Line("old"), Ct);

		// Act
		var entries = (await TransferLogFile.ReadAsync(Paths, Ct)).AssertOk();

		// Assert
		Assert.Equal(["old", "new"], entries.Select(x => x.Key));
	}

	public void Dispose() =>
		folder.Delete(recursive: true);

	private static string Line(string key) =>
		"2026-12-23T08:46:55.785Z security: client @0x7 192.0.2.53#1: request has invalid signature: " +
		$"TSIG {key}: tsig verify failure (BADKEY)";
}

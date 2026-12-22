// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Domain;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Bind.Tests;

/// <summary>
/// Putting files in place and back, with no real tools.
/// </summary>
public sealed class ZoneFilesTests : IDisposable
{
	private readonly DirectoryInfo folder =
		Directory.CreateTempSubdirectory("rivendell-tests-");

	private BindPaths Paths =>
		new(folder.FullName);

	private string ZonePath =>
		Paths.ZonePath(ExampleCom);

	private static CancellationToken Ct =>
		TestContext.Current.CancellationToken;

	[Fact]
	public async Task Undo_Puts_The_Previous_File_Back()
	{
		// Arrange
		(await PutAsync("one")).AssertOk();

		// Act
		var swap = (await PutAsync("two")).AssertOk();
		var during = await File.ReadAllTextAsync(ZonePath, Ct);
		var result = ZoneFiles.Undo(swap);

		// Assert
		result.AssertOk();
		Assert.Equal("two", during);
		Assert.Equal("one", await File.ReadAllTextAsync(ZonePath, Ct));
	}

	[Fact]
	public async Task Undo_Deletes_A_File_That_Replaced_Nothing()
	{
		// Arrange
		var swap = (await PutAsync("one")).AssertOk();

		// Act
		var result = ZoneFiles.Undo(swap);

		// Assert
		result.AssertOk();
		Assert.False(File.Exists(ZonePath));
	}

	// the file holds the keys, and BIND reads it as another user in the same group (#69)
	[Fact]
	public async Task Nobody_But_The_Group_Can_Read_The_Configuration()
	{
		if (OperatingSystem.IsWindows()) // the analyser only understands this, and not SkipWhen
		{
			Assert.Skip("Windows has no file modes.");
			return;
		}

		// Arrange: as the last version left them
		await File.WriteAllTextAsync(Paths.ConfPath, "", Ct);
		await File.WriteAllTextAsync(Paths.ConfPath + ".tmp", "", Ct);
		await File.WriteAllTextAsync(Paths.ConfPath + ".prev", "", Ct);

		// Act: twice, so that the previous file has keys in it too
		foreach (var zone in new[] { With(), With() with { Name = Name("example.org") } })
		{
			(await ZoneFiles.PutConfAsync(
				Paths, (_, _, _) => R.Wrap(new ProcessOutput(0, "", "")).AsTask(), [zone], Ct)).AssertOk();
		}

		// Assert
		const UnixFileMode expected = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
		Assert.Equal(expected, File.GetUnixFileMode(Paths.ConfPath));
		Assert.Equal(expected, File.GetUnixFileMode(Paths.ConfPath + ".prev"));
	}

	// BIND is another user in the same group, and writes its signed copies and journals beside the zone files (#28)
	[Fact]
	public async Task The_Zones_Folder_Can_Be_Written_To_By_The_Group()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Skip("Windows has no Unix file modes.");
			return; // the analyser doesn't know that Skip never returns
		}

		// Act
		var result = await PutAsync("one");

		// Assert
		result.AssertOk();
		Assert.True(File.GetUnixFileMode(Path.GetDirectoryName(ZonePath)!).HasFlag(UnixFileMode.GroupWrite));
	}

	// BIND obeys every one of these, except where it is only text, which is refused too because that is simpler
	[Theory]
	[InlineData("$INCLUDE /etc/passwd")]
	[InlineData("$include /etc/passwd")]
	[InlineData("\"$INCLUDE\" /etc/passwd")]
	[InlineData("( $INCLUDE /etc/passwd )")]
	[InlineData("$GENERATE 1-9999999 h$ A 192.0.2.1")]
	[InlineData("www 900 IN TXT \"$INCLUDE\"")]
	public async Task A_Pasted_File_That_Names_Other_Files_Is_Not_Given_To_The_Tool(string line)
	{
		// Arrange
		var ran = false;

		// Act
		var result = await ZoneFiles.CompileZoneAsync(
			Paths,
			(_, _, _) =>
			{
				ran = true;
				return R.Wrap(new ProcessOutput(0, "", "")).AsTask();
			},
			ExampleCom,
			"www 900 IN A 192.0.2.1\n" + line,
			Ct);

		// Assert
		Assert.False(result.AssertOk().Passed);
		Assert.Contains("can't be used here", Assert.Single(result.AssertOk().Messages));
		Assert.False(ran);
	}

	[Theory]
	[InlineData(0, true, "compiled")]
	[InlineData(1, false, "")]
	public async Task Compile_Keeps_Only_The_Messages_That_Say_Something(int exitCode, bool passed, string text)
	{
		// Act
		var result = await ZoneFiles.CompileZoneAsync(
			Paths,
			(_, args, _) => R.Wrap(new ProcessOutput(
				exitCode,
				"compiled",
				$"{args[^1]}:4: ignoring out-of-zone data\nloading {args[^1]}\n" +
				"zone example.com/IN: loaded serial 1\nOK\n")).AsTask(),
			ExampleCom,
			"one",
			Ct);

		// Assert
		var compiled = result.AssertOk();
		Assert.Equal((passed, text), (compiled.Passed, compiled.Text));
		Assert.Equal(["line 4: ignoring out-of-zone data", "loading zone file"], compiled.Messages);
		Assert.Empty(folder.EnumerateFiles("*", SearchOption.AllDirectories));
	}

	[Theory]
	[InlineData(0, true)]
	[InlineData(1, false)]
	public async Task Check_Says_What_The_Tool_Said_And_Leaves_The_File_In_Place(int exitCode, bool passed)
	{
		// Arrange
		(await PutAsync("one")).AssertOk();
		var read = "";

		// Act
		var result = await ZoneFiles.CheckZoneAsync(
			Paths,
			async (_, args, ct) =>
			{
				read = await File.ReadAllTextAsync(args[^1], ct);
				return new ProcessOutput(exitCode, $"{args[^1]}:2: ", "it is odd\n");
			},
			ExampleCom,
			"two",
			Ct);

		// Assert
		Assert.Equal(new(passed, "zone file:2: it is odd"), result.AssertOk());
		Assert.Equal("two", read);
		Assert.Equal("one", await File.ReadAllTextAsync(ZonePath, Ct));
		Assert.Single(Directory.GetFiles(Path.GetDirectoryName(ZonePath)!));
	}

	[Fact]
	public async Task Check_Fails_If_The_Tool_Can_Not_Be_Run()
	{
		// Act
		var result = await ZoneFiles.CheckZoneAsync(
			Paths, (_, _, _) => R.Fail("no such tool").AsTask<ProcessOutput>(), ExampleCom, "one", Ct);

		// Assert
		Assert.Equal("no such tool", result.AssertFailure().ToString());
		Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(ZonePath)!));
	}

	[Theory]
	[InlineData(0)] // the tool refuses the file
	[InlineData(1)] // the tool can't be run
	public async Task A_File_That_Can_Not_Be_Checked_Is_Not_Put_In_Place(int how)
	{
		// Arrange
		(await PutAsync("one")).AssertOk();
		Result<ProcessOutput>[] results = [new ProcessOutput(1, "line 2: ", "bad"), R.Fail("no such tool")];

		// Act
		var result = await PutAsync("two", results[how]);

		// Assert
		result.AssertFailure();
		Assert.Equal("one", await File.ReadAllTextAsync(ZonePath, Ct));
	}

	[Fact]
	public async Task A_Refused_File_Returns_Everything_The_Tool_Printed()
	{
		var result = await PutAsync("one", new ProcessOutput(1, "line 2: ", "bad\n"));

		Assert.Equal("named-checkzone failed: line 2: bad", result.AssertFailure().ToString());
	}

	[Fact]
	public async Task A_File_Is_Current_Only_If_It_Holds_Exactly_The_Text()
	{
		(await ZoneFiles.IsCurrentAsync(ZonePath, "one", Ct)).AssertFalse();
		(await PutAsync("one")).AssertOk();

		(await ZoneFiles.IsCurrentAsync(ZonePath, "one", Ct)).AssertTrue();
		(await ZoneFiles.IsCurrentAsync(ZonePath, "one\n", Ct)).AssertFalse();
	}

	[Fact]
	public async Task RemoveZone_Deletes_What_Bind_Made_But_Not_Another_Zones_Files()
	{
		// Arrange
		var other = Paths.ZonePath(Name("example.com.db.example"));
		(await PutAsync("one")).AssertOk();
		(await PutAsync("two")).AssertOk();
		foreach (var path in (string[])[ZonePath + ".signed", ZonePath + ".signed.jnl", ZonePath + ".jbk", other])
		{
			await File.WriteAllTextAsync(path, "", Ct);
		}

		// Act
		var result = ZoneFiles.RemoveZone(Paths, ExampleCom);

		// Assert
		result.AssertOk();
		Assert.Equal([Path.GetFullPath(other)], Directory.GetFiles(Path.GetDirectoryName(ZonePath)!));
	}

	public void Dispose() =>
		folder.Delete(recursive: true);

	private Task<Result<Swap>> PutAsync(string text) =>
		PutAsync(text, new ProcessOutput(0, "OK", ""));

	private Task<Result<Swap>> PutAsync(string text, Result<ProcessOutput> output) =>
		ZoneFiles.PutZoneAsync(Paths, (_, _, _) => output.AsTask(), ExampleCom, text, Ct);
}

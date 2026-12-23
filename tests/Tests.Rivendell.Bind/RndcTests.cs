// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Domain;

namespace Rivendell.Bind.Tests;

/// <summary>
/// Reading what <c>rndc status</c> and <c>rndc zonestatus</c> print. <see cref="RealBindTests"/> has the real one.
/// </summary>
public class RndcTests
{
	private static CancellationToken Ct =>
		TestContext.Current.CancellationToken;

	[Fact]
	public async Task The_Version_And_Start_Are_Read()
	{
		// Arrange
		const string output =
			"""
			version: BIND 9.20.30 (Stable Release) <id:769c3fb>
			running on 3bf09347feb8: Linux x86_64 6.18.58
			boot time: Wed, 23 Dec 2026 19:22:28 GMT
			last configured: Wed, 23 Dec 2026 20:00:00 GMT
			server is up and running
			""";

		// Act
		var status = await StatusAsync(new ProcessOutput(0, output, ""));

		// Assert
		Assert.Equal(new("9.20.30", new(2026, 12, 23, 19, 22, 28, TimeSpan.Zero)), status.AssertOk());
	}

	[Theory]
	[InlineData("rndc: connect failed: 127.0.0.1#953: connection refused")]
	[InlineData("rndc: recv failed: timed out")] // it has hung
	public async Task Bind_Is_Unavailable_If_It_Does_Not_Answer(string error)
	{
		// Act
		var failure = (await StatusAsync(new ProcessOutput(1, "", error))).AssertFailure();

		// Assert
		failure.AssertKind(FailureKind.Unavailable);
		Assert.Contains(error, failure.ToString());
	}

	// BIND may be running, so the status page must not say that it isn't
	[Fact]
	public async Task Anything_Else_Does_Not_Mean_That_Bind_Is_Down()
	{
		// Act
		var noKey = await StatusAsync(new ProcessOutput(
			1, "", "rndc: neither /etc/bind/rndc.conf nor /etc/bind/rndc.key was found"));
		var unreadable = await StatusAsync(new ProcessOutput(0, "something else", ""));
		var notRun = await StatusAsync(R.Fail("Could not run rndc"));

		// Assert
		Assert.NotEqual(FailureKind.Unavailable, noKey.AssertFailure().Kind);
		Assert.NotEqual(FailureKind.Unavailable, unreadable.AssertFailure().Kind);
		Assert.NotEqual(FailureKind.Unavailable, notRun.AssertFailure().Kind);
	}

	[Theory]
	[InlineData("serial: 2026122301\nnodes: 1")]
	[InlineData("serial: 2026122301\nsigned serial: 2026122303\nnodes: 1")]
	public async Task The_Serial_Of_The_File_Is_Read_And_Not_The_Signed_One(string output) =>
		Assert.Equal(
			2026122301u, (await SerialAsync(new ProcessOutput(0, "name: example.com\n" + output, ""))).AssertOk().AssertSome());

	[Theory]
	[InlineData("rndc: 'zonestatus' failed: zone not loaded")]
	[InlineData("rndc: 'zonestatus' failed: not found\nno matching zone 'example.com' in any view")]
	public async Task A_Zone_That_Bind_Does_Not_Have_Has_No_Serial(string error) =>
		(await SerialAsync(new ProcessOutput(1, "", error))).AssertOk().AssertNone();

	// these say nothing about the zone, so they must not look as if BIND doesn't have it
	[Fact]
	public async Task Not_Being_Able_To_Ask_For_The_Serial_Is_A_Failure()
	{
		// Act
		var down = await SerialAsync(new ProcessOutput(1, "", "rndc: connect failed: 127.0.0.1#953: connection refused"));
		var unreadable = await SerialAsync(new ProcessOutput(0, "something else", ""));

		// Assert
		down.AssertFailure();
		unreadable.AssertFailure();
	}

	private static Task<Result<Maybe<uint>>> SerialAsync(ProcessOutput output) =>
		Rndc.LoadedSerialAsync((_, _, _) => R.Wrap(output).AsTask(), DomainName.Parse("example.com").AssertOk(), Ct);

	private static Task<Result<BindStatus>> StatusAsync(Result<ProcessOutput> output) =>
		Rndc.StatusAsync((_, _, _) => output.AsTask(), Ct);
}

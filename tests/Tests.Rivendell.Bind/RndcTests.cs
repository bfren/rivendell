// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

namespace Rivendell.Bind.Tests;

/// <summary>
/// Reading what <c>rndc status</c> prints. <see cref="RealBindTests"/> has the real one.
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

	private static Task<Result<BindStatus>> StatusAsync(Result<ProcessOutput> output) =>
		Rndc.StatusAsync((_, _, _) => output.AsTask(), Ct);
}

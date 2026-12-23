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

	// the status page shows BIND as not working only if it can't be reached
	[Fact]
	public async Task Only_A_Refusal_Means_That_Bind_Is_Not_Running()
	{
		// Act
		var refused = await StatusAsync(new ProcessOutput(1, "", "rndc: connect failed: connection refused"));
		var unreadable = await StatusAsync(new ProcessOutput(0, "something else", ""));
		var notRun = await StatusAsync(R.Fail("Could not run rndc"));

		// Assert
		refused.AssertFailure().AssertKind(FailureKind.Unavailable);
		Assert.Contains("connection refused", refused.AssertFailure().ToString());
		Assert.NotEqual(FailureKind.Unavailable, unreadable.AssertFailure().Kind);
		Assert.NotEqual(FailureKind.Unavailable, notRun.AssertFailure().Kind);
	}

	private static Task<Result<BindStatus>> StatusAsync(Result<ProcessOutput> output) =>
		Rndc.StatusAsync((_, _, _) => output.AsTask(), Ct);
}

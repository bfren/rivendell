// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using Rivendell.Bind;
using static Rivendell.App.Tests.PublishFixture;

namespace Rivendell.App.Tests;

public class SystemCheckerTests
{
	private static readonly Failure NoAnswer =
		R.Fail("no answer").WithKind(FailureKind.Unavailable);

	private static readonly BindStatus Running =
		new("9.20.30", Now);

	private static readonly ImmutableArray<IPAddress> LetIn =
		[IPAddress.Parse("192.0.2.1")];

	[Fact]
	public async Task When_The_Relay_Last_Answered_Is_Kept_After_It_Stops_Answering()
	{
		// Arrange
		var now = Now;
		Result<string> answer = "key=\t8.8.8.8:51820\n";
		var checker = new SystemChecker(Deps() with { Endpoints = _ => answer.AsTask(), Now = () => now });

		// Act
		var returned = await checker.EndpointsAsync(Ct);
		answer = NoAnswer;
		now = Now.AddMinutes(1);
		await checker.EndpointsAsync(Ct);

		// Assert: Ddns gets the answer as it was
		Assert.Equal("key=\t8.8.8.8:51820\n", returned.AssertOk());
		var last = checker.Found.Relay.AssertSome();
		last.Endpoints.AssertFailure();
		Assert.Equal(now, last.At);
		Assert.Equal(Now, checker.Found.LastAnswered.AssertSome());
	}

	[Fact]
	public async Task An_Error_From_The_Relay_Is_An_Answer()
	{
		// Arrange
		var checker = new SystemChecker(Deps() with
		{
			Endpoints = _ => R.Fail("it answered 500").WithKind(FailureKind.Unexpected).AsTask<string>(),
		});

		// Act
		await checker.EndpointsAsync(Ct);

		// Assert
		Assert.Equal(Now, checker.Found.LastAnswered.AssertSome());
	}

	[Fact]
	public async Task Being_Stopped_Is_Not_Remembered_As_A_Failure()
	{
		// Arrange
		using var stop = new CancellationTokenSource();
		var checker = new SystemChecker(Deps() with
		{
			Endpoints = async _ =>
			{
				await stop.CancelAsync();
				return NoAnswer;
			},
		});

		// Act
		await checker.EndpointsAsync(stop.Token);

		// Assert
		checker.Found.Relay.AssertNone();
	}

	[Fact]
	public async Task The_Checks_Go_On_After_An_Exception_And_Keep_Failures()
	{
		// Arrange
		var asked = 0;
		var log = new List<string>();
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
		var checker = new SystemChecker(Deps() with
		{
			RemoteVersion = async _ =>
			{
				switch (++asked)
				{
					case 1:
						throw new InvalidOperationException("it is broken");
					case 2:
						return NoAnswer;
					default:
						await stop.CancelAsync();
						return R.Wrap(M.Wrap("0.0.1")); // stopped, so not remembered
				}
			},
		});
		await checker.EndpointsAsync(Ct);

		// Act
		await checker.RunAsync(TimeSpan.FromMilliseconds(1), f => log.Add(f.ToString()), stop.Token)
			.WaitAsync(TimeSpan.FromSeconds(30), Ct);

		// Assert: one that failed doesn't hide the other, or what Ddns found
		Assert.Single(log);
		Assert.Equal(3, asked);
		checker.Found.RemoteVersion.AssertSome().AssertFailure();
		Assert.Equal(LetIn, checker.Found.Secondaries.AssertSome().AssertOk().AssertSome());
		Assert.Equal(Running, checker.Found.Bind.AssertSome().AssertOk());
		Assert.Equal(Now, checker.Found.At.AssertSome());
		checker.Found.Relay.AssertSome();
	}

	private static SystemCheckDeps Deps() =>
		new(
			Endpoints: _ => R.Wrap("key=\t8.8.8.8:51820\n").AsTask(),
			RemoteVersion: _ => R.Wrap(M.Wrap("0.5.0")).AsTask(),
			Secondaries: _ => R.Wrap(M.Wrap(LetIn)).AsTask(),
			Bind: _ => R.Wrap(Running).AsTask(),
			Now: () => Now);
}

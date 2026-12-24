// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Bind;
using static Rivendell.App.Tests.PublishFixture;

namespace Rivendell.App.Tests;

public class TestAlertTests
{
	private static readonly StatusDeps Deps =
		GetStatusTests.FakeDeps("3.50.4", "DiG 9.20.31");

	[Fact]
	public async Task Opening_The_Page_Tests_Nothing()
	{
		// Arrange
		var deps = Deps with
		{
			TestHome = Home(() => throw new InvalidOperationException("home")),
			TestRemote = _ => throw new InvalidOperationException("remote"),
		};

		// Act
		var model = (await GetStatus.HandleAsync(deps, Ct)).AssertOk();

		// Assert
		Assert.Equal(["Home", "Remote"], model.Alerts.Select(x => x.Name));
		Assert.All(model.Alerts, x => x.TestUrl.AssertSome());
		Assert.All(model.Alerts, x => x.Pill.AssertNone());
	}

	[Fact]
	public async Task Home_Has_No_Test_Without_A_Topic_Even_If_One_Is_Asked_For()
	{
		// Act
		var model = (await TestAlert.HomeAsync(Deps, Ct)).AssertOk();

		// Assert
		var home = model.Alerts[0];
		home.TestUrl.AssertNone();
		home.Pill.AssertNone();
		Assert.Contains("./rv alerts", Assert.Single(home.Details));
	}

	[Fact]
	public async Task Each_Result_Is_Shown_Only_For_The_Machine_That_Was_Tested()
	{
		// Arrange
		var deps = Deps with { TestHome = Home(() => R.Fail("ntfy answered 403")) };

		// Act
		var home = (await TestAlert.HomeAsync(deps, Ct)).AssertOk().Alerts;
		var remote = (await TestAlert.RemoteAsync(deps, Ct)).AssertOk().Alerts;

		// Assert
		Assert.Equal("not sent", home[0].Pill.AssertSome().Meaning);
		Assert.Contains("403", Assert.Single(home[0].Details));
		home[1].Pill.AssertNone();
		remote[0].Pill.AssertNone();
		Assert.Equal("sent", remote[1].Pill.AssertSome().Meaning);
		Assert.Equal(["Sent. Check that it arrived."], remote[1].Details);
	}

	[Theory]
	[InlineData(RemoteTest.NotSetUp, "run ./rv alerts there")]
	[InlineData(RemoteTest.TooSoon, "one test a minute")]
	[InlineData(RemoteTest.TooOld, "Upgrade the remote")]
	public async Task The_Remote_Can_Say_Why_It_Sent_Nothing(RemoteTest result, string expected)
	{
		// Arrange
		var deps = Deps with { TestRemote = _ => R.Wrap(result).AsTask() };

		// Act
		var remote = (await TestAlert.RemoteAsync(deps, Ct)).AssertOk().Alerts[1];

		// Assert
		Assert.Equal("not sent", remote.Pill.AssertSome().Meaning);
		Assert.Contains(expected, Assert.Single(remote.Details));
	}

	// './rv alerts test' on the remote doesn't need the tunnel, but is no help if ntfy refused the alert
	[Theory]
	[InlineData(nameof(FailureKind.Unavailable), true)]
	[InlineData(nameof(FailureKind.Unexpected), false)]
	public async Task Only_A_Remote_That_Does_Not_Answer_Has_To_Be_Tested_From_There(string kind, bool expected)
	{
		// Arrange
		var failure = R.Fail("no luck")
			.WithKind(kind == nameof(FailureKind.Unavailable) ? FailureKind.Unavailable : FailureKind.Unexpected);
		var deps = Deps with { TestRemote = _ => failure.AsTask<RemoteTest>() };

		// Act
		var remote = (await TestAlert.RemoteAsync(deps, Ct)).AssertOk().Alerts[1];

		// Assert
		Assert.Equal(expected, remote.Details.Any(x => x.Contains("./rv alerts test")));
		Assert.Contains(remote.Details, x => x.Contains("no luck"));
	}

	// deploy/setup/rv reads these
	[Fact]
	public async Task The_Command_Returns_What_Rv_Expects()
	{
		// Act
		var unset = await TestAlert.CommandAsync(M.None, Ct);
		var sent = await TestAlert.CommandAsync(Home(() => R.True), Ct);
		var failed = await TestAlert.CommandAsync(Home(() => R.Fail("ntfy answered 403")), Ct);

		// Assert
		Assert.Equal(("unset", "sent"), (unset, sent));
		Assert.Contains("ntfy answered 403", failed);
	}

	private static Maybe<Func<CancellationToken, Task<Result<bool>>>> Home(Func<Result<bool>> send) =>
		M.Wrap<Func<CancellationToken, Task<Result<bool>>>>(_ => send().AsTask());
}

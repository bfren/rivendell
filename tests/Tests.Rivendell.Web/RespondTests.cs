// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin.Domain;
using Merlin.Plume;
using Merlin.Replies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Rivendell.App;

namespace Rivendell.Web.Tests;

public class RespondTests
{
	[Fact]
	public async Task A_Failure_Keeps_Its_Values_In_The_Problem()
	{
		// Act
		var result = await FailAsync(R.Fail("'{Name}' is not valid", "a_b").WithKind(FailureKind.Invalid));

		// Assert
		var reply = Assert.IsType<ProblemReply>(result.AssertOk());
		Assert.Equal(400, reply.Status.Value);
		Assert.Equal("'a_b' is not valid", reply.Content.Detail);
	}

	[Theory]
	[InlineData(nameof(FailureKind.Invalid), 400)]
	[InlineData(nameof(FailureKind.NotFound), 404)]
	[InlineData(nameof(FailureKind.Unexpected), 500)]
	[InlineData(nameof(FailureKind.Unavailable), 503)]
	[InlineData(nameof(FailureKind.Timeout), 504)]
	public async Task Each_Kind_Of_Failure_Has_Its_Own_Status_And_Keeps_Its_Message(string kind, int status)
	{
		// Act
		var result = await FailAsync(R.Fail("the reason").WithKind(new(kind)));

		// Assert: Merlin would hide the message of a 5xx
		var reply = Assert.IsType<ProblemReply>(result.AssertOk());
		Assert.Equal(status, reply.Status.Value);
		Assert.Equal("the reason", reply.Content.Detail);
	}

	[Fact]
	public async Task A_Failure_Is_Logged_Before_It_Is_Shown()
	{
		// Arrange
		var logger = new ListLogger();

		// Act
		_ = await FailAsync(R.Fail("BIND is not answering").WithKind(FailureKind.Unavailable), logger);

		// Assert: the page replaces the failure, so nothing else would log it
		Assert.Contains("BIND is not answering", Assert.Single(logger.Messages));
	}

	[Fact]
	public async Task A_Failure_Is_Not_Logged_When_The_Browser_Has_Gone()
	{
		// Arrange
		var logger = new ListLogger();

		// Act: what a handler returns when the browser drops the request, e.g. after a click on another link
		_ = await FailAsync(R.Fail("The operation was cancelled").WithKind(FailureKind.Cancelled), logger, gone: true);

		// Assert
		Assert.Empty(logger.Messages);
	}

	[Fact]
	public void A_Form_That_Was_Saved_Goes_To_The_Next_Page()
	{
		// Act
		var result = Respond.Submitted(new Done<FormModel>("/providers"), NoView);

		// Assert
		var reply = result.AssertOk();
		Assert.Equal(302, reply.Status.Value);
		Assert.Equal("/providers", reply.Headers["Location"]);
		// site.js reads it, so it can't be HttpOnly (#81)
		Assert.Equal("rivendell-done=Saved; Path=/; Max-Age=30; SameSite=Strict", reply.Headers["Set-Cookie"]);
	}

	[Fact]
	public void A_Form_That_Was_Refused_Is_Shown_Again_With_Status_422()
	{
		// Act
		var result = Respond.Submitted(new Again<FormModel>(ProviderPages.New(FormValues.Empty)), x => Views.ProviderForm(x, "ben"));

		// Assert
		Assert.Equal(422, result.AssertOk().Status.Value);
	}

	private static Task<Result<Reply>> FailAsync(Failure failure, ILogger? logger = null, bool gone = false) =>
		Respond.Failures()(_ => failure.AsTask<Reply>())(new(
			new DefaultHttpContext { RequestAborted = new(canceled: gone) },
			logger ?? NullLogger.Instance,
			new(),
			RouteValuesDictionary.Empty,
			new()));

	private sealed class ListLogger : ILogger
	{
		public List<string> Messages { get; } =
			[];

		public IDisposable? BeginScope<TState>(TState state)
			where TState : notnull =>
			null;

		public bool IsEnabled(LogLevel logLevel) =>
			true;

		public void Log<TState>(
			LogLevel logLevel,
			EventId eventId,
			TState state,
			Exception? exception,
			Func<TState, Exception?, string> formatter) =>
			Messages.Add(formatter(state, exception));
	}

	private static Html NoView(FormModel form) =>
		throw new InvalidOperationException("The view should not run");
}

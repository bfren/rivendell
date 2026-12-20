// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin.Domain;
using Merlin.Plume;
using Merlin.Replies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Rivendell.App;

namespace Rivendell.Web.Tests;

public class RespondTests
{
	[Fact]
	public async Task A_Handler_That_Fails_Shows_The_Failure_With_Its_Values()
	{
		// Arrange
		var handler = Respond.Failures()(_ => R.Fail<Reply>("'{Name}' is not valid", "a_b").AsTask());

		// Act
		var result = await handler(
			new(new DefaultHttpContext(), NullLogger.Instance, new(), RouteValuesDictionary.Empty, new()));

		// Assert
		var reply = Assert.IsType<HtmlReply>(result.AssertOk());
		Assert.Equal(400, reply.Status.Value);
		Assert.Contains("Error 400", reply.Content);
		Assert.Contains("&#x27;a_b&#x27; is not valid", reply.Content);
	}

	[Theory]
	[InlineData(nameof(FailureKind.Invalid), 400)]
	[InlineData(nameof(FailureKind.Unauthenticated), 401)]
	[InlineData(nameof(FailureKind.Forbidden), 403)]
	[InlineData(nameof(FailureKind.NotFound), 404)]
	[InlineData(nameof(FailureKind.Conflict), 409)]
	[InlineData(nameof(FailureKind.Unexpected), 500)]
	[InlineData(nameof(FailureKind.Unavailable), 503)]
	public void Each_Kind_Of_Failure_Has_Its_Own_Status_And_Shows_Its_Message(string kind, int status)
	{
		// Act
		var result = Respond.Fail(R.Fail("the reason").WithKind(new(kind)));

		// Assert: Merlin would hide the message of a 500 or 503
		var reply = Assert.IsType<HtmlReply>(result.AssertOk());
		Assert.Equal(status, reply.Status.Value);
		Assert.Contains("the reason", reply.Content);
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
	}

	[Fact]
	public void A_Form_That_Was_Refused_Is_Shown_Again_With_Status_422()
	{
		// Act
		var result = Respond.Submitted(new Again<FormModel>(ProviderPages.New()), Views.Form);

		// Assert
		Assert.Equal(422, result.AssertOk().Status.Value);
	}

	private static Html NoView(FormModel form) =>
		throw new InvalidOperationException("The view should not run");
}

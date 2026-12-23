// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin.Domain;
using Merlin.Replies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace Rivendell.Web.Tests;

public class PagesTests
{
	[Fact]
	public void The_Next_Serial_Uses_The_Clock_It_Is_Given_And_The_Date_In_Utc()
	{
		// Arrange: already the 20th two hours east of UTC, but still the 19th in UTC
		var now = new DateTimeOffset(2026, 12, 20, 0, 30, 0, TimeSpan.FromHours(2));
		var http = new DefaultHttpContext();
		http.Request.QueryString = new("?current=2026010100");

		// Act
		var result = Pages.NextSerial(() => now)(new(
			http,
			NullLogger.Instance,
			new(),
			RouteValuesDictionary.Empty,
			new()));

		// Assert
		var reply = Assert.IsType<TextReply>(result.AssertOk());
		Assert.Equal("2026121900", reply.Content);
	}
}

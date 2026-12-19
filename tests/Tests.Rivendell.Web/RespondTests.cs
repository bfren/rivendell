// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Microsoft.AspNetCore.Http.HttpResults;
using RazorSlices;
using Rivendell.App;

namespace Rivendell.Web.Tests;

public class RespondTests
{
	private static readonly Result<string> Failed =
		R.Fail("'{Name}' is not valid", "a_b");

	[Fact]
	public void Text_Shows_A_Failure_With_Its_Values()
	{
		// Act
		var result = Respond.Text(Failed, x => x);

		// Assert
		var content = Assert.IsType<ContentHttpResult>(result);
		Assert.Equal(400, content.StatusCode);
		Assert.Equal("'a_b' is not valid", content.ResponseContent);
	}

	[Fact]
	public void Page_Shows_A_Failure_With_Its_Values()
	{
		// Act
		var result = Respond.Page(Failed, _ => throw new InvalidOperationException("The view should not run"));

		// Assert: the status is on the slice, which would otherwise set it back to 200
		var slice = Assert.IsAssignableFrom<RazorSlice<ErrorModel>>(result);
		Assert.Equal(400, slice.StatusCode);
		Assert.Equal(new ErrorModel(400, "'a_b' is not valid"), slice.Model);
	}

	[Theory]
	[InlineData(nameof(FailureKind.Invalid), 400)]
	[InlineData(nameof(FailureKind.Unauthenticated), 401)]
	[InlineData(nameof(FailureKind.Forbidden), 403)]
	[InlineData(nameof(FailureKind.NotFound), 404)]
	[InlineData(nameof(FailureKind.Conflict), 409)]
	[InlineData(nameof(FailureKind.Unexpected), 500)]
	[InlineData(nameof(FailureKind.Unavailable), 503)]
	public void Each_Kind_Of_Failure_Has_Its_Own_Status(string kind, int status)
	{
		// Act
		var result = Respond.Fail(R.Fail("no").WithKind(new(kind)));

		// Assert
		Assert.Equal(status, Assert.IsAssignableFrom<RazorSlice>(result).StatusCode);
	}

	[Fact]
	public void A_Form_That_Was_Saved_Goes_To_The_Next_Page()
	{
		// Arrange
		Submitted<FormModel> saved = new Done<FormModel>("/providers");

		// Act
		var result = Respond.Submitted(R.Wrap(saved), Slices.Form.Create);

		// Assert
		Assert.Equal("/providers", Assert.IsType<RedirectHttpResult>(result).Url);
	}

	[Fact]
	public void A_Form_That_Was_Refused_Is_Shown_Again_With_Status_422()
	{
		// Arrange
		Submitted<FormModel> refused = new Again<FormModel>(ProviderPages.New());

		// Act
		var result = Respond.Submitted(R.Wrap(refused), Slices.Form.Create);

		// Assert
		Assert.Equal(422, Assert.IsAssignableFrom<RazorSlice>(result).StatusCode);
	}
}

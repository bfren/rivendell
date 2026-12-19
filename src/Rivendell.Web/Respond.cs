// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using RazorSlices;
using Rivendell.App;
using Wrap;

namespace Rivendell.Web;

/// <summary>
/// The one place that turns a <see cref="Result{T}"/> into an HTTP response (design §4.11, rule 5).
/// </summary>
internal static class Respond
{
	public static IResult Page<T>(Result<T> result, Func<T, RazorSlice> view) =>
		result switch
		{
			Ok<T>(var value) => view(value),
			Failure f => Fail(f),
		};

	/// <summary>
	/// Goes to the next page if a form was saved, or shows it again if it was refused or has to be confirmed. If it
	/// was refused, the status is 422, which htmx 4 puts in the page like any other.
	/// </summary>
	public static IResult Submitted<T>(Result<Submitted<T>> result, Func<T, RazorSlice> view) =>
		result switch
		{
			Ok<Submitted<T>>(Done<T>(var url)) => Results.Redirect(url),
			Ok<Submitted<T>>(Again<T>(var page)) =>
				WithStatus(StatusCodes.Status422UnprocessableEntity, view(page)),
			Ok<Submitted<T>>(Preview<T>(var page)) => view(page),
			Failure f => Fail(f),
		};

	public static IResult Text<T>(Result<T> result, Func<T, string> text) =>
		result switch
		{
			Ok<T>(var value) => Results.Text(text(value)),
			Failure f => Results.Text(f.ToString(), statusCode: StatusOf(f)),
		};

	public static IResult Fail(Failure failure) =>
		WithStatus(StatusOf(failure), Slices.Error.Create(new(StatusOf(failure), failure.ToString())));

	// on the slice, because a slice sets the status of the response to its own
	private static RazorSlice WithStatus(int status, RazorSlice slice)
	{
		slice.StatusCode = status;
		return slice;
	}

	private static int StatusOf(Failure failure) =>
		failure.Kind switch
		{
			var x when x == FailureKind.Unauthenticated => StatusCodes.Status401Unauthorized,
			var x when x == FailureKind.Forbidden => StatusCodes.Status403Forbidden,
			var x when x == FailureKind.NotFound => StatusCodes.Status404NotFound,
			var x when x == FailureKind.Conflict => StatusCodes.Status409Conflict,
			var x when x == FailureKind.Unexpected => StatusCodes.Status500InternalServerError,
			var x when x == FailureKind.Unavailable || x == FailureKind.Timeout =>
				StatusCodes.Status503ServiceUnavailable,
			_ => StatusCodes.Status400BadRequest,
		};
}

/// <summary>
/// View model for the error page.
/// </summary>
public sealed record ErrorModel(int Status, string Message);

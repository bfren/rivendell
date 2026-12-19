// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Wrap;

namespace Rivendell.Web;

/// <summary>
/// The one place that turns a <see cref="Result{T}"/> into an HTTP response (design §4.11, rule 5).
/// </summary>
internal static class Respond
{
	public static IResult Page<T>(Result<T> result, Func<T, IResult> view) =>
		result switch
		{
			Ok<T>(var value) => view(value),
			Failure f => Error(StatusCodes.Status400BadRequest, f.ToString()),
		};

	public static IResult Text<T>(Result<T> result, Func<T, string> text) =>
		result switch
		{
			Ok<T>(var value) => Results.Text(text(value)),
			Failure f => Results.Text(f.ToString(), statusCode: StatusCodes.Status400BadRequest),
		};

	private static WithStatus Error(int status, string message) =>
		new WithStatus(status, Slices.Error.Create(new ErrorModel(status, message)));
}

/// <summary>
/// View model for the error page.
/// </summary>
public sealed record ErrorModel(int Status, string Message);

/// <summary>
/// Sets the status code, then runs the wrapped result.
/// </summary>
internal sealed record WithStatus(int Status, IResult Inner) : IResult
{
	public Task ExecuteAsync(HttpContext httpContext)
	{
		httpContext.Response.StatusCode = Status;
		return Inner.ExecuteAsync(httpContext);
	}
}

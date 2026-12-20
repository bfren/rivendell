// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin.Domain;
using Merlin.Plume;
using Merlin.Replies;
using Rivendell.App;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Web;

/// <summary>
/// Turns what a handler returned into a reply. <see cref="Fail"/> is the one place that does it for a failure
/// (design §4.11, rule 5).
/// </summary>
internal static class Respond
{
	/// <summary>
	/// Goes to the next page if a form was saved, or shows it again if it was refused or has to be confirmed. If it
	/// was refused, the status is 422, which htmx 4 puts in the page like any other.
	/// </summary>
	public static Result<Reply> Submitted<T>(Submitted<T> submitted, Func<T, Html> view) =>
		submitted switch
		{
			Done<T>(var url) => Reply.Redirect(url),
			Again<T>(var page) => Page(view(page), Status.UnprocessableEntity),
			Preview<T>(var page) => Reply.Html(view(page)),
		};

	/// <summary>
	/// Makes a hook that shows a page for each failure.
	/// </summary>
	public static Hook Failures() =>
		next => async req => await next(req) switch
		{
			Failure f => Fail(f),
			Ok<Reply>(var reply) => reply,
		};

	/// <summary>
	/// Returns the page for a failure. Not left to Merlin, which hides the message of a 5xx: the only user is the owner,
	/// who needs to see it.
	/// </summary>
	public static Result<Reply> Fail(Failure failure) =>
		Page(Views.Error(StatusOf(failure).Value, failure.ToString()), StatusOf(failure));

	private static Result<Reply> Page(Html page, Status status) =>
		Reply.Html(page).Map(reply => reply with { Status = status });

	private static Status StatusOf(Failure failure) =>
		failure.Kind switch
		{
			var x when x == FailureKind.Unauthenticated => Status.Unauthorised,
			var x when x == FailureKind.Forbidden => Status.Forbidden,
			var x when x == FailureKind.NotFound => Status.NotFound,
			var x when x == FailureKind.Conflict => Status.Conflict,
			var x when x == FailureKind.Unexpected => Status.InternalServerError,
			var x when x == FailureKind.Unavailable || x == FailureKind.Timeout => Status.ServiceUnavailable,
			_ => Status.BadRequest,
		};
}

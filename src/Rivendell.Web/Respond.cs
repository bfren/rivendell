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
/// Turns what a handler returned into a reply. <see cref="Failures"/> is the one place that does it for a failure
/// (design §4.11, rule 5).
/// </summary>
internal static class Respond
{
	/// <summary>
	/// The cookie that says what a form has done, for the next page to show once (#81). <c>site.js</c> reads it and
	/// removes it, because a redirect has no page of its own to say it on.
	/// </summary>
	public const string DoneCookie =
		"rivendell-done";

	/// <summary>
	/// Goes to the next page if a form was saved, or shows it again if it was refused or has to be confirmed. If it
	/// was refused, the status is 422, which htmx 4 puts in the page like any other.
	/// </summary>
	public static Result<Reply> Submitted<T>(Submitted<T> submitted, Func<T, Html> view) =>
		submitted switch
		{
			Done<T>(var url, var message) => Reply.Redirect(url).Map(reply => reply with
			{
				Headers = reply.Headers.SetItem(
					"Set-Cookie",
					$"{DoneCookie}={message}; Path=/; Max-Age=30; SameSite=Strict"),
			}),
			Again<T>(var page) => Page(view(page), Status.UnprocessableEntity),
			Preview<T>(var page) => Reply.Html(view(page)),
		};

	/// <summary>
	/// Makes a hook that shows an error as a page. <c>Hook.ErrorPages</c> isn't given the request, which has the user's
	/// name for the menu, so this makes one for each request (#72).
	/// </summary>
	public static Hook ErrorPages() =>
		next => req =>
			Hook.ErrorPages(x => Reply.Html(Views.Error(x.Status, x.Detail ?? x.Title, Guard.UserName(req))))(next)(req);

	/// <summary>
	/// Makes a hook that logs each failure and turns it into a problem with its message, which
	/// <see cref="ErrorPages"/> shows as a page. Merlin hides the message of a 5xx, but the only user is the owner,
	/// who needs to see it.
	/// </summary>
	public static Hook Failures() =>
		next => async req =>
		{
			var result = await next(req);

			// nobody is there to read a page, and Merlin logs nothing for a client that has gone
			if (result is not Failure f || req.Cancellation.IsCancellationRequested)
			{
				return result;
			}

			// nothing else logs a failure once this has turned it into a reply (#50)
			req.Logger.TryLog(f);
			return Reply.Error(f).Bind(reply => reply is ProblemReply p
				? Reply.Problem(p.Content with { Detail = f.ToString() })
				: R.Wrap(reply));
		};

	/// <summary>
	/// Returns a page with a status other than 200.
	/// </summary>
	public static Result<Reply> Page(Html page, Status status) =>
		Reply.Html(page).Map(reply => reply with { Status = status });
}

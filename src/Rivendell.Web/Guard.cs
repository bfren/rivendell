// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Microsoft.AspNetCore.Antiforgery;
using Wrap;

namespace Rivendell.Web;

/// <summary>
/// Who can use the app.
/// </summary>
/// <param name="UserHeader">The header the proxy puts the user's name in.</param>
/// <param name="StandIn">
/// Who to treat a request with no such header as coming from, to run the app without the proxy, or an empty string to
/// refuse it.
/// </param>
internal sealed record Access(string UserHeader, string StandIn);

/// <summary>
/// Refuses requests that didn't come through the proxy, and changes that didn't come from one of our own pages (design
/// §4.10). It runs before everything else, so a new route can't be left out.
/// </summary>
internal static class Guard
{
	/// <summary>
	/// The one page that anything can ask for, so a health check needs no user.
	/// </summary>
	public const string HealthPath =
		"/healthz";

	public static async Task RunAsync(HttpContext ctx, RequestDelegate next, Access access)
	{
		if (ctx.Request.Path == HealthPath)
		{
			await next(ctx);
		}
		else if (string.IsNullOrWhiteSpace(ctx.Request.Headers[access.UserHeader]) && access.StandIn.Length == 0)
		{
			await Respond.Fail(R
				.Fail("This request did not come through the proxy")
				.WithKind(FailureKind.Unauthenticated)).ExecuteAsync(ctx);
		}
		else if (!await ctx.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(ctx))
		{
			// always valid for GET and the other methods that change nothing
			await Respond.Fail(R
				.Fail("This page is out of date, so nothing was changed. Reload it and try again.")
				.WithKind(FailureKind.Forbidden)).ExecuteAsync(ctx);
		}
		else
		{
			await next(ctx);
		}
	}

	/// <summary>
	/// Sets the cookie that goes with the token in <see cref="Headers"/>. The views can't do it, because the response
	/// has started by the time they run.
	/// </summary>
	public static Task SetCookieAsync(HttpContext ctx, RequestDelegate next)
	{
		ctx.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(ctx);
		return next(ctx);
	}

	/// <summary>
	/// Returns the headers that htmx adds to every request, as JSON.
	/// </summary>
	public static string Headers(HttpContext ctx)
	{
		// both are safe in JSON: the name is ours and the token is base64url
		var tokens = ctx.RequestServices.GetRequiredService<IAntiforgery>().GetTokens(ctx);
		return $$"""{"{{tokens.HeaderName}}":"{{tokens.RequestToken}}"}""";
	}
}

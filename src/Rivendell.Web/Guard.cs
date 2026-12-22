// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Security.Principal;
using System.Text.Json;
using Merlin;
using Merlin.Domain;
using Wrap.Extensions;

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
/// Refuses requests that didn't come through the proxy (design §4.10). It is middleware and not a hook, because hooks
/// don't run for static files. It runs before everything else, so a new route can't be left out.
/// </summary>
internal static class Guard
{
	/// <summary>
	/// The one page that anything can ask for, so a health check needs no user.
	/// </summary>
	public const string HealthPath =
		"/healthz";

	// a reply needs these to write itself, but a page has no JSON in it
	private static readonly JsonSerializerOptions NoJson =
		new();

	/// <summary>
	/// Refuses a request that has no user, and puts the user's name on any other, for <see cref="UserName"/>.
	/// </summary>
	public static Task RunAsync(HttpContext ctx, RequestDelegate next, Access access)
	{
		var sent = ctx.Request.Headers[access.UserHeader].ToString();
		var name = string.IsNullOrWhiteSpace(sent) ? access.StandIn : sent;
		if (name.Length > 0)
		{
			ctx.User = new(new GenericIdentity(name));
			return next(ctx);
		}

		return ctx.Request.Path == HealthPath
			? next(ctx)
			: Respond
				.Page(Views.NoUser(), Status.Unauthorised)
				.BindAsync(reply => reply.WriteAsync(ctx.Response, NoJson, ctx.RequestAborted));
	}

	/// <summary>
	/// Returns the name of whoever is logged in, or an empty string if a request to <see cref="HealthPath"/> has no user.
	/// </summary>
	public static string UserName(Req req) =>
		req.User.Identity?.Name ?? "";
}

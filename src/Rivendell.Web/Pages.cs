// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Merlin;
using Merlin.Domain;
using Merlin.Replies;
using Rivendell.App;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.Web;

/// <summary>
/// Adapter handlers: parse the request, call the App handler, turn what it returns into a reply.
/// </summary>
internal static class Pages
{
	public static HandlerAsync Activity(StatusDeps deps) => req =>
		from number in req.QueryOrNone<int>("page")
		from page in GetActivity.HandleAsync(number.UnwrapOr(1), deps, req.Cancellation)
		from reply in Reply.Html(Views.Activity(page, Guard.UserName(req)))
		select reply;

	public static HandlerAsync Backups(BackupsDeps deps) => req =>
		GetBackups.Handle(deps).Bind(page => Reply.Html(Views.Backups(page, Guard.UserName(req)))).AsTask();

	public static HandlerAsync Status(StatusDeps deps) =>
		StatusPage(deps, GetStatus.HandleAsync);

	public static HandlerAsync TestHome(StatusDeps deps) =>
		StatusPage(deps, TestAlert.HomeAsync);

	public static HandlerAsync TestRemote(StatusDeps deps) =>
		StatusPage(deps, TestAlert.RemoteAsync);

	private static HandlerAsync StatusPage(
		StatusDeps deps,
		Func<StatusDeps, CancellationToken, Task<Result<StatusModel>>> handle) => req =>
		from status in handle(deps, req.Cancellation)
		from reply in Reply.Html(Views.Status(status, Guard.UserName(req)))
		select reply;
}

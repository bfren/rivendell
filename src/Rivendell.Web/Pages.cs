// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Globalization;
using Merlin;
using Merlin.Domain;
using Merlin.Replies;
using Rivendell.App;
using Rivendell.Domain;
using Wrap.Linq;

namespace Rivendell.Web;

/// <summary>
/// Adapter handlers: parse the request, call the App handler, turn what it returns into a reply.
/// </summary>
internal static class Pages
{
	public static HandlerAsync Status(StatusDeps deps) => req =>
		from status in GetStatus.HandleAsync(deps, req.Cancellation)
		from reply in Reply.Html(Views.Status(status, Guard.UserName(req)))
		select reply;

	/// <summary>
	/// Plain-text summary for the scripted AOT check.
	/// </summary>
	public static HandlerAsync AotText(StatusDeps deps) => req =>
		from m in GetStatus.HandleAsync(deps, req.Cancellation)
		from reply in Reply.Text(
			$"aot={(m.IsAot ? "yes" : "no")}\nsqlite={m.Sqlite}\ndig={m.Dig}\nruntime={m.Runtime}\n")
		select reply;

	/// <summary>
	/// <c>/serial/next?current=2026121901</c> — shows explicit, typed request parsing.
	/// </summary>
	public static Handler NextSerial(Func<DateTimeOffset> now) => req =>
		from current in req.Query<uint>("current")
		let next = Serial.Next(current, DateOnly.FromDateTime(now().UtcDateTime))
		from reply in Reply.Text(next.ToString(CultureInfo.InvariantCulture))
		select reply;
}

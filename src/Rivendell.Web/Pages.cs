using System.Globalization;
using Rivendell.App;
using Rivendell.Domain;
using Wrap.Extensions;

namespace Rivendell.Web;

/// <summary>
/// Adapter handlers: parse the request, call the App handler, turn its Result into a response.
/// </summary>
internal static class Pages
{
    public static async Task<IResult> Status(HttpContext ctx, StatusDeps deps) =>
        Respond.Page(await GetStatus.HandleAsync(deps, ctx.RequestAborted), Slices.Status.Create);

    /// <summary>
    /// Plain-text summary for the scripted AOT check.
    /// </summary>
    public static async Task<IResult> AotText(HttpContext ctx, StatusDeps deps) =>
        Respond.Text(
            await GetStatus.HandleAsync(deps, ctx.RequestAborted),
            m => $"aot={(m.IsAot ? "yes" : "no")}\nsqlite={m.Sqlite}\ndig={m.Dig}\nruntime={m.Runtime}\n");

    /// <summary>
    /// <c>/serial/next?current=2026121901</c> — shows explicit, typed request parsing.
    /// </summary>
    public static Task<IResult> NextSerial(HttpContext ctx) =>
        Task.FromResult(
            Respond.Text(
                Parse.Query<uint>(ctx, "current")
                    .Map(current => Serial.Next(current, DateOnly.FromDateTime(DateTime.UtcNow))),
                next => next.ToString(CultureInfo.InvariantCulture)));
}

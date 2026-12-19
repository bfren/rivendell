// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
using Microsoft.Extensions.Primitives;
using Rivendell.App;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Web;

/// <summary>
/// Explicit request parsing into typed values via <see cref="IParsable{TSelf}"/> — no model binding
/// (AOT-safe, and the same approach as Merlin's typed route parameters).
/// </summary>
internal static class Parse
{
	public static Result<T> Query<T>(HttpContext ctx, string name)
		where T : IParsable<T> =>
		ctx.Request.Query.TryGetValue(name, out var values)
		&& T.TryParse(values.ToString(), CultureInfo.InvariantCulture, out var value)
			? value
			: R.Fail("Missing or invalid query value: " + name);

	/// <summary>
	/// Returns an ID from the address, such as <c>zone</c> in <c>/zones/{zone}</c>.
	/// </summary>
	public static Result<long> Id(HttpContext ctx, string name) =>
		M.Parse<long>(ctx.GetRouteValue(name) as string ?? "", CultureInfo.InvariantCulture)
			.ToResult(() => R.Fail("There is no such page").WithKind(FailureKind.NotFound));

	/// <summary>
	/// Returns the query values as a form that is partly filled in.
	/// </summary>
	public static FormValues Query(HttpContext ctx) =>
		Values(ctx.Request.Query);

	/// <summary>
	/// Returns the form that was sent, or an empty one if there was none. A form that can't be read is the sender's
	/// mistake, not ours.
	/// </summary>
	public static Task<Result<FormValues>> FormAsync(HttpContext ctx) =>
		R.TryAsync(async () => ctx.Request.HasFormContentType
			? Values(await ctx.Request.ReadFormAsync(ctx.RequestAborted))
			: FormValues.Empty)
		.MapFailureAsync(f => f.WithMessage("The form could not be read").WithKind(FailureKind.Invalid));

	private static FormValues Values(IEnumerable<KeyValuePair<string, StringValues>> values) =>
		new(values.ToImmutableDictionary(x => x.Key, x => x.Value.ToString()));
}

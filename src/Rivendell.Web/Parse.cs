// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Globalization;
using Wrap;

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
}

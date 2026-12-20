// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Merlin;
using Microsoft.Extensions.Primitives;
using Rivendell.App;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Web;

/// <summary>
/// Passes on the text of a form, as it was sent. The handler in <c>Rivendell.App</c> parses it, because each problem
/// has to go back beside its field with what was typed.
/// </summary>
internal static class Parse
{
	/// <summary>
	/// Returns the query values as a form that is partly filled in.
	/// </summary>
	public static FormValues Query(Req req) =>
		Values(req.Query);

	/// <summary>
	/// Returns the form that was sent, or a failure if it can't be read.
	/// </summary>
	public static Task<Result<FormValues>> FormAsync(Req req) =>
		req.Form().MapAsync(Values);

	private static FormValues Values(IEnumerable<KeyValuePair<string, StringValues>> values) =>
		new(values.ToImmutableDictionary(x => x.Key, x => x.Value.ToString()));
}

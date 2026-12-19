// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Rivendell.Domain;
using Wrap;

namespace Rivendell.App;

/// <summary>
/// View model for the status page.
/// </summary>
public sealed record StatusModel(
	string Runtime,
	bool IsAot,
	string Sqlite,
	string Dig,
	uint ExampleNextSerial,
	DateTimeOffset RenderedAt);

/// <summary>
/// Effects the status handler needs, as plain functions — trivially faked in tests.
/// </summary>
public sealed record StatusDeps(
	Func<CancellationToken, Task<Result<string>>> SqliteVersion,
	Func<CancellationToken, Task<Result<string>>> DigVersion,
	Func<DateTimeOffset> Now);

/// <summary>
/// Status page / AOT check handler. A handler is a plain function: typed input and dependencies
/// in, <see cref="Result{T}"/> out — no host types (design §4.11).
/// </summary>
public static class GetStatus
{
	/// <summary>
	/// Example serial used to show <see cref="Serial.Next"/> running in the published app.
	/// </summary>
	public const uint ExampleSerial = 2026121901;

	/// <summary>
	/// Return what the status page shows: the runtime, the SQLite and <c>dig</c> versions, and an example next serial.
	/// </summary>
	/// <param name="deps">Effects to call.</param>
	/// <param name="ct">Cancellation token, passed to each effect.</param>
	/// <returns>The view model. A dependency that failed is described in it, so the result is never a failure.</returns>
	public static async Task<Result<StatusModel>> HandleAsync(StatusDeps deps, CancellationToken ct)
	{
		var sqlite = await deps.SqliteVersion(ct);
		var dig = await deps.DigVersion(ct);
		var now = deps.Now();

		return new StatusModel(
			Runtime: RuntimeInformation.FrameworkDescription,
			IsAot: !RuntimeFeature.IsDynamicCodeSupported,
			Sqlite: Describe(sqlite),
			Dig: Describe(dig),
			ExampleNextSerial: Serial.Next(ExampleSerial, DateOnly.FromDateTime(now.UtcDateTime)),
			RenderedAt: now);
	}

	private static string Describe(Result<string> result) =>
		result switch
		{
			Ok<string>(var value) => value,
			Failure f => "unavailable: " + f.ToString(),
		};
}

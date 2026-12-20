// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Wrap;
using Wrap.Extensions;

namespace Rivendell.Bind;

/// <summary>
/// Asks the relay where home's tunnel comes from (design §5.1).
/// </summary>
public static class Relay
{
	// the relay is a public machine, so if it is taken over it must not be able to send the app to another address at
	// home, keep it waiting or fill its memory
	private static readonly HttpClient Client =
		new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
		{
			Timeout = TimeSpan.FromSeconds(5),
			MaxResponseContentBufferSize = 1024,
		};

	/// <summary>
	/// Ask for home's current address.
	/// </summary>
	/// <param name="relay">Where the relay answers, inside the tunnel.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>What it answered, which has not been checked, or a failure if it did not answer properly.</returns>
	public static Task<Result<string>> EndpointsAsync(Uri relay, CancellationToken ct) =>
		R.TryAsync(() => Client.GetStringAsync(relay, ct))
			.MapFailureAsync(x => R
				.Fail("The relay could not be asked for home's address: {Reason}", $"{x}")
				.WithKind(FailureKind.Unavailable));
}

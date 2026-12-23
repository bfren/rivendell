// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net.Http.Headers;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Bind;

/// <summary>
/// Where to send alerts.
/// </summary>
/// <param name="Address">The topic's address, such as <c>https://ntfy.sh/my-topic</c>.</param>
/// <param name="Token">The access token that the topic needs.</param>
public sealed record NtfyTopic(Uri Address, string Token);

/// <summary>
/// Sends alerts to <see href="https://ntfy.sh">ntfy</see>.
/// </summary>
public static class Ntfy
{
	private static readonly HttpClient Client =
		new(new SocketsHttpHandler
		{
			AllowAutoRedirect = false, // a redirected POST can become a GET, which would look as if it had been sent
			PooledConnectionLifetime = TimeSpan.FromMinutes(5), // or a new address for the server would never be noticed
		})
		{
			Timeout = TimeSpan.FromSeconds(10),
		};

	/// <summary>
	/// Send an alert.
	/// </summary>
	/// <param name="topic">Where to send it.</param>
	/// <param name="text">What it says.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// True, or a failure if the server can't be reached or doesn't accept it, which never has the topic or token in it.
	/// </returns>
	public static Task<Result<bool>> SendAsync(NtfyTopic topic, string text, CancellationToken ct) =>
		R.TryAsync(async () =>
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, topic.Address)
			{
				Content = new StringContent(text),
				Headers = { Authorization = new AuthenticationHeaderValue("Bearer", topic.Token) },
			};
			request.Headers.Add("Title", "Rivendell");
			using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
			return response.IsSuccessStatusCode
				? R.True
				: R.Fail("ntfy answered {Status} when it was sent an alert", (int)response.StatusCode)
					.WithKind(FailureKind.Unexpected);
		})
			.MapFailureAsync(x => R
				.Fail("An alert could not be sent to ntfy: {Reason}", x.ToString())
				.WithKind(FailureKind.Unavailable))
			.BindAsync(x => x);
}

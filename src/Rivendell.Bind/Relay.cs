// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Bind;

/// <summary>
/// Asks the relay where home's tunnel comes from, and which version it is.
/// </summary>
public static partial class Relay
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
	/// <returns>
	/// What it answered, which has not been checked, or a failure: <see cref="FailureKind.Unavailable"/> if it did not
	/// answer, or <see cref="FailureKind.Unexpected"/> if it answered with an error or something that can't be read.
	/// </returns>
	public static Task<Result<string>> EndpointsAsync(Uri relay, CancellationToken ct) =>
		AskAsync(relay, "home's address", ct).BindAsync(x => x.Text());

	/// <summary>
	/// Ask which version of Rivendell the remote has.
	/// </summary>
	/// <param name="relay">Where the relay answers, inside the tunnel.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The version, or <c>None</c> if the remote is too old to say, or a failure if it did not answer or what it answered
	/// does not look like a version.
	/// </returns>
	public static Task<Result<Maybe<string>>> VersionAsync(Uri relay, CancellationToken ct) =>
		AskAsync(new(relay, "/version"), "its version", ct).BindAsync(x =>
			x.Status == HttpStatusCode.NotFound
				? R.Wrap<Maybe<string>>(M.None)
				: x.Text().Bind(Version));

	// the text is left out of the failure, because it could say anything
	private static Result<Maybe<string>> Version(string text) =>
		VersionPattern().IsMatch(text.Trim())
			? M.Wrap(text.Trim())
			: R.Fail("The relay's answer is not a version").WithKind(FailureKind.Unexpected);

	private static Task<Result<Answer>> AskAsync(Uri address, string what, CancellationToken ct) =>
		R.TryAsync(async () =>
		{
			try
			{
				using var response = await Client.GetAsync(address, ct);

				// not as a string, which would use whatever encoding the relay names
				var body = Encoding.ASCII.GetString(await response.Content.ReadAsByteArrayAsync(ct));
				return R.Wrap(new Answer(what, response.StatusCode, body));
			}
			catch (HttpRequestException e) when (e.HttpRequestError
				is HttpRequestError.InvalidResponse
				or HttpRequestError.ConfigurationLimitExceeded
				or HttpRequestError.ResponseEnded)
			{
				// it did answer, so the tunnel is up. The exception is left out, because it can repeat what was sent
				return R.Fail("The relay's answer could not be read when it was asked for {What}", what)
					.WithKind(FailureKind.Unexpected);
			}
		})
			.MapFailureAsync(x => R
				.Fail("The relay could not be asked for {What}: {Reason}", what, x.ToString())
				.WithKind(FailureKind.Unavailable))
			.BindAsync(x => x);

	[GeneratedRegex(@"^[0-9]{1,5}(\.[0-9]{1,5}){2}(-[0-9A-Za-z.]{1,30})?\z")]
	private static partial Regex VersionPattern();

	private sealed record Answer(string What, HttpStatusCode Status, string Body)
	{
		// only the number, because the relay chooses the words that go with it
		public Result<string> Text() =>
			Status == HttpStatusCode.OK
				? Body
				: R.Fail("The relay answered {Status} when it was asked for {What}", (int)Status, What)
					.WithKind(FailureKind.Unexpected);
	}
}

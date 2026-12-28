// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Bind;

/// <summary>
/// What came of asking the remote to send a test alert.
/// </summary>
public enum RemoteTest
{
	/// <summary>ntfy accepted it, which doesn't mean that it reached anyone.</summary>
	Sent,

	/// <summary>The remote has nowhere to send alerts.</summary>
	NotSetUp,

	/// <summary>The remote sends one a minute at most, and has just sent one.</summary>
	TooSoon,

	/// <summary>The remote's version can't do this.</summary>
	TooOld,
}

/// <summary>
/// Asks the relay where home's tunnel comes from, which version it is, which addresses it lets in, and to send a test
/// alert.
/// </summary>
public static partial class Relay
{
	// the relay is a public machine, so if it is taken over it must not be able to send the app to another address at
	// home, keep it waiting or fill its memory
	private static readonly HttpClient Client =
		MakeClient(TimeSpan.FromSeconds(5));

	// the relay waits up to 10 seconds for ntfy before it answers
	private static readonly HttpClient PatientClient =
		MakeClient(TimeSpan.FromSeconds(20));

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
		AskAsync(Client, HttpMethod.Get, relay, "home's address", ct).BindAsync(x => x.Text());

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
		AskAsync(Client, HttpMethod.Get, new(relay, "/version"), "its version", ct).BindAsync(x =>
			x.Status == HttpStatusCode.NotFound
				? R.Wrap<Maybe<string>>(M.None)
				: x.Text().Bind(Version));

	/// <summary>
	/// Ask which addresses the relay lets in.
	/// </summary>
	/// <param name="relay">Where the relay answers, inside the tunnel.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The addresses, or <c>None</c> if the remote is too old to say, or a failure if it did not answer or what it
	/// answered is not a list of IPv4 addresses.
	/// </returns>
	public static Task<Result<Maybe<ImmutableArray<IPAddress>>>> SecondariesAsync(Uri relay, CancellationToken ct) =>
		AskAsync(Client, HttpMethod.Get, new(relay, "/secondaries"), "the addresses that it lets in", ct).BindAsync(x =>
			x.Status == HttpStatusCode.NotFound
				? R.Wrap<Maybe<ImmutableArray<IPAddress>>>(M.None)
				: x.Text().Bind(Secondaries));

	/// <summary>
	/// Ask the remote to send a test alert.
	/// </summary>
	/// <param name="relay">Where the relay answers, inside the tunnel.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// What came of it, or a failure: <see cref="FailureKind.Unavailable"/> if the relay did not answer, or
	/// <see cref="FailureKind.Unexpected"/> if ntfy did not accept the alert or the relay's answer can't be read.
	/// </returns>
	public static Task<Result<RemoteTest>> TestAlertAsync(Uri relay, CancellationToken ct) =>
		AskAsync(PatientClient, HttpMethod.Post, new(relay, "/cgi-bin/test-alert"), "a test alert", ct).BindAsync(x =>
			x.Status == HttpStatusCode.NotFound
				? RemoteTest.TooOld
				: x.Text().Bind(Tested));

	// what rivendell.nu and cgi-bin/test-alert in the relay write. Anything else is left out of the failure, as below
	private static Result<RemoteTest> Tested(string text) =>
		text.Trim() switch
		{
			"sent" => RemoteTest.Sent,
			"unset" => RemoteTest.NotSetUp,
			"wait" => RemoteTest.TooSoon,
			var x when NtfyPattern().IsMatch(x) =>
				R.Fail("On the remote, {Reason}", x).WithKind(FailureKind.Unexpected),
			_ => R.Fail("The relay's answer about a test alert is not one that it gives").WithKind(FailureKind.Unexpected),
		};

	// the text is left out of the failure, because it could say anything
	private static Result<Maybe<string>> Version(string text) =>
		VersionPattern().IsMatch(text.Trim())
			? M.Wrap(text.Trim())
			: R.Fail("The relay's answer is not a version").WithKind(FailureKind.Unexpected);

	// the text is left out of the failure, as above
	private static Result<Maybe<ImmutableArray<IPAddress>>> Secondaries(string text) =>
		text.Trim().Split(',').Select(Secondary).Collect().Match(
			fNone: () => R.Fail("The relay's answer is not a list of IPv4 addresses").WithKind(FailureKind.Unexpected),
			fSome: x => R.Wrap(M.Wrap(x.ToImmutableArray())));

	// TryParse also takes forms such as '1' and '010.0.0.1', which are not written back the same
	private static Maybe<IPAddress> Secondary(string text) =>
		IPAddress.TryParse(text, out var address)
		&& address.AddressFamily == AddressFamily.InterNetwork
		&& address.ToString() == text
			? address
			: M.None;

	private static HttpClient MakeClient(TimeSpan timeout) =>
		new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
		{
			Timeout = timeout,
			MaxResponseContentBufferSize = 4096, // about 250 addresses that it lets in, the longest answer
		};

	private static Task<Result<Answer>> AskAsync(
		HttpClient client,
		HttpMethod method,
		Uri address,
		string what,
		CancellationToken ct) =>
		R.TryAsync(async () =>
		{
			try
			{
				using var request = new HttpRequestMessage(method, address);
				using var response = await client.SendAsync(request, ct);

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

	[GeneratedRegex(@"^ntfy (answered [0-9]{3}|could not be reached)\z")]
	private static partial Regex NtfyPattern();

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

// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Rivendell.Bind.Tests;

/// <summary>
/// Asking a pretend relay, which answers one request with exactly the given text.
/// </summary>
public class RelayTests
{
	private static CancellationToken Ct =>
		TestContext.Current.CancellationToken;

	// busybox's httpd gives no length, and closes the connection at the end
	[Fact]
	public async Task The_Answer_Is_Returned() =>
		Assert.Equal("key=\t8.8.4.4:51820\n", (await AskAsync("200 OK", "key=\t8.8.4.4:51820\n")).AssertOk());

	// a relay that has been taken over could otherwise use the app to reach other addresses at home
	[Fact]
	public async Task A_Redirect_Is_Not_Followed()
	{
		// Arrange
		using var other = new TcpListener(IPAddress.Loopback, 0);
		other.Start();

		// Act
		var result = await AskAsync($"302 Found\r\nLocation: http://{other.LocalEndpoint}/", "");

		// Assert
		Assert.Contains("302", result.AssertFailure().ToString());
		Assert.False(other.Pending());
	}

	[Fact]
	public async Task An_Answer_That_Is_Too_Long_Is_A_Failure() =>
		(await AskAsync("200 OK", new string('x', 5000))).AssertFailure().AssertKind(FailureKind.Unexpected);

	// the exception for one that isn't HTTP repeats what was sent
	[Theory]
	[InlineData("visit example.net")]
	[InlineData("200 OK\r\nvisit example.net")]
	[InlineData("200 OK\r\nContent-Type: text/plain; charset=example.net")]
	[InlineData("200 OK\r\nContent-Length: 100")] // cut off, because less than that is sent
	public async Task What_The_Relay_Sends_Is_Never_In_The_Reason_For_A_Failure(string status)
	{
		// Act
		var result = await AskVersionAsync(status, "visit example.net");

		// Assert
		var failure = result.AssertFailure();
		failure.AssertKind(FailureKind.Unexpected);
		Assert.DoesNotContain("example.net", failure.ToString());
	}

	[Fact]
	public async Task No_Answer_Is_A_Failure()
	{
		// Arrange
		var nowhere = new Uri("http://127.0.0.1:1");

		// Act
		var endpoints = await Relay.EndpointsAsync(nowhere, Ct);
		var version = await Relay.VersionAsync(nowhere, Ct);
		var test = await Relay.TestAlertAsync(nowhere, Ct);

		// Assert
		endpoints.AssertFailure().AssertKind(FailureKind.Unavailable);
		version.AssertFailure().AssertKind(FailureKind.Unavailable);
		test.AssertFailure().AssertKind(FailureKind.Unavailable);
	}

	// it shows that the tunnel is up, so it must not look like no answer. The relay chooses the words, so they are left out
	[Fact]
	public async Task An_Error_Is_Not_The_Same_As_No_Answer()
	{
		// Act
		var failure = (await AskAsync("500 Visit example.net", "")).AssertFailure();

		// Assert
		failure.AssertKind(FailureKind.Unexpected);
		Assert.Contains("500", failure.ToString());
		Assert.DoesNotContain("example.net", failure.ToString());
	}

	[Theory]
	[InlineData("0.5.0\n", "0.5.0")]
	[InlineData("1.0.0-rc.5", "1.0.0-rc.5")]
	public async Task The_Version_Is_Returned(string body, string expected) =>
		Assert.Equal(expected, (await AskVersionAsync("200 OK", body)).AssertOk().AssertSome());

	[Fact]
	public async Task A_Remote_That_Is_Too_Old_Has_No_Version() =>
		(await AskVersionAsync("404 Not Found", "0.1.0")).AssertOk().AssertNone();

	// the remote isn't trusted, and this is shown on a page
	[Theory]
	[InlineData("200 OK", "")]
	[InlineData("200 OK", "<b>0.5.0</b>")]
	[InlineData("200 OK", "0.5.0 visit example.net")]
	[InlineData("200 OK", "0.5.0\nexample.net")]
	[InlineData("302 Found\r\nLocation: http://127.0.0.1:1/", "0.5.0")]
	public async Task Anything_Else_Is_Refused_And_Not_Repeated(string status, string body)
	{
		// Act
		var failure = (await AskVersionAsync(status, body)).AssertFailure();

		// Assert
		failure.AssertKind(FailureKind.Unexpected);
		Assert.DoesNotContain("example.net", failure.ToString());
		Assert.DoesNotContain("<b>", failure.ToString());
	}

	[Fact]
	public async Task The_Addresses_That_The_Relay_Lets_In_Are_Returned() =>
		Assert.Equal(
			["192.0.2.1", "198.51.100.2"],
			(await AskSecondariesAsync("200 OK", "192.0.2.1,198.51.100.2\n"))
				.AssertOk().AssertSome().Select(x => x.ToString()));

	// this many didn't fit in the limit that was enough for the other answers
	[Fact]
	public async Task A_Long_List_Of_Addresses_Can_Be_Read() =>
		Assert.Equal(
			200,
			(await AskSecondariesAsync("200 OK", string.Join(',', Enumerable.Repeat("198.51.100.200", 200))))
				.AssertOk().AssertSome().Length);

	[Fact]
	public async Task A_Remote_That_Is_Too_Old_Does_Not_Say_Which_Addresses_It_Lets_In() =>
		(await AskSecondariesAsync("404 Not Found", "192.0.2.1")).AssertOk().AssertNone();

	[Theory]
	[InlineData("")]
	[InlineData("192.0.2.1,")]
	[InlineData("192.0.2.1,example.net")]
	[InlineData("192.0.2.1\nexample.net")]
	[InlineData("192.0.2.0/24")]
	[InlineData("2001:db8::1")]
	[InlineData("1")]
	[InlineData("010.0.0.1")]
	public async Task Anything_But_IPv4_Addresses_Is_Refused_And_Not_Repeated(string body)
	{
		// Act
		var failure = (await AskSecondariesAsync("200 OK", body)).AssertFailure();

		// Assert
		failure.AssertKind(FailureKind.Unexpected);
		Assert.EndsWith("is not a list of IPv4 addresses", failure.ToString());
	}

	[Theory]
	[InlineData("200 OK", "sent\n", RemoteTest.Sent)]
	[InlineData("200 OK", "unset\n", RemoteTest.NotSetUp)]
	[InlineData("200 OK", "wait\n", RemoteTest.TooSoon)]
	[InlineData("404 Not Found", "sent", RemoteTest.TooOld)]
	public async Task What_Came_Of_A_Test_Alert_Is_Returned(string status, string body, RemoteTest expected) =>
		Assert.Equal(expected, (await AskTestAsync(status, body)).AssertOk());

	// the tunnel is up, so none of these may look like no answer
	[Theory]
	[InlineData("200 OK", "ntfy answered 403\n", "ntfy answered 403")]
	[InlineData("200 OK", "ntfy could not be reached\n", "ntfy could not be reached")]
	[InlineData("200 OK", "ntfy answered 403 visit example.net", "not one that it gives")]
	[InlineData("200 OK", "sent visit example.net", "not one that it gives")]
	[InlineData("200 OK", "", "not one that it gives")]
	[InlineData("405 Visit example.net", "sent", "405")]
	public async Task A_Test_Alert_That_Was_Not_Sent_Says_Why_But_Repeats_Nothing_Else(
		string status,
		string body,
		string expected)
	{
		// Act
		var failure = (await AskTestAsync(status, body)).AssertFailure();

		// Assert
		failure.AssertKind(FailureKind.Unexpected);
		Assert.Contains(expected, failure.ToString());
		Assert.DoesNotContain("example.net", failure.ToString());
	}

	private static Task<Result<RemoteTest>> AskTestAsync(string status, string body) =>
		AskAsync(status, body, "POST /cgi-bin/test-alert ", Relay.TestAlertAsync);

	private static Task<Result<string>> AskAsync(string status, string body) =>
		AskAsync(status, body, "GET / ", Relay.EndpointsAsync);

	private static Task<Result<Maybe<ImmutableArray<IPAddress>>>> AskSecondariesAsync(string status, string body) =>
		AskAsync(status, body, "GET /secondaries ", Relay.SecondariesAsync);

	private static Task<Result<Maybe<string>>> AskVersionAsync(string status, string body) =>
		AskAsync(status, body, "GET /version ", Relay.VersionAsync);

	private static async Task<Result<T>> AskAsync<T>(
		string status,
		string body,
		string request,
		Func<Uri, CancellationToken, Task<Result<T>>> ask)
	{
		using var relay = new TcpListener(IPAddress.Loopback, 0);
		relay.Start();
		var asked = ask(new($"http://{relay.LocalEndpoint}"), Ct);

		using (var client = await relay.AcceptTcpClientAsync(Ct))
		{
			var stream = client.GetStream();
			var sent = new byte[1024];
			var length = await stream.ReadAtLeastAsync(sent, 1, cancellationToken: Ct);
			Assert.StartsWith(request, Encoding.ASCII.GetString(sent, 0, length));
			await stream.WriteAsync(
				Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\n\r\n{body}"), Ct);
		}

		return await asked;
	}
}

// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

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
		(await AskAsync("200 OK", new string('x', 5000))).AssertFailure();

	[Fact]
	public async Task No_Answer_Is_A_Failure() =>
		Assert.Equal(
			FailureKind.Unavailable,
			(await Relay.EndpointsAsync(new("http://127.0.0.1:1"), Ct)).AssertFailure().Kind);

	private static async Task<Result<string>> AskAsync(string status, string body)
	{
		using var relay = new TcpListener(IPAddress.Loopback, 0);
		relay.Start();
		var asked = Relay.EndpointsAsync(new($"http://{relay.LocalEndpoint}"), Ct);

		using (var client = await relay.AcceptTcpClientAsync(Ct))
		{
			var stream = client.GetStream();
			await stream.ReadAtLeastAsync(new byte[1024], 1, cancellationToken: Ct);
			await stream.WriteAsync(
				Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\n\r\n{body}"), Ct);
		}

		return await asked;
	}
}

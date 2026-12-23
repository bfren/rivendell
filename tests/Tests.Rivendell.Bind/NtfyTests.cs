// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Rivendell.Bind.Tests;

/// <summary>
/// Sending an alert to a pretend ntfy, which answers one request.
/// </summary>
public class NtfyTests
{
	private static CancellationToken Ct =>
		TestContext.Current.CancellationToken;

	[Fact]
	public async Task An_Alert_Is_Posted_With_The_Token_And_A_Title()
	{
		// Act
		var (result, sent) = await SendAsync("200 OK");

		// Assert
		result.AssertOk();
		Assert.StartsWith("POST /topic ", sent);
		Assert.Contains("\r\nAuthorization: Bearer secret\r\n", sent);
		Assert.Contains("\r\nTitle: Rivendell\r\n", sent);
		Assert.EndsWith("\r\n\r\nCafé is out of date", sent);
	}

	// a redirect isn't followed, so it must not look as if the alert was sent. The log must not have the topic or token
	[Theory]
	[InlineData("403 Forbidden")]
	[InlineData("302 Found\r\nLocation: http://127.0.0.1:1/")]
	public async Task Anything_But_Success_Is_A_Failure_Without_The_Topic_Or_Token(string status)
	{
		// Act
		var (result, _) = await SendAsync(status);

		// Assert
		var failure = result.AssertFailure().ToString();
		Assert.Contains(status[..3], failure);
		Assert.DoesNotContain("secret", failure);
		Assert.DoesNotContain("topic", failure);
	}

	[Fact]
	public async Task No_Answer_Is_A_Failure_Without_The_Topic_Or_Token()
	{
		// Act
		var result = await Ntfy.SendAsync(new(new("http://127.0.0.1:1/topic"), "secret"), "text", Ct);

		// Assert
		var failure = result.AssertFailure();
		failure.AssertKind(FailureKind.Unavailable);
		Assert.DoesNotContain("secret", failure.ToString());
		Assert.DoesNotContain("topic", failure.ToString());
	}

	private static async Task<(Result<bool> Result, string Sent)> SendAsync(string status)
	{
		using var server = new TcpListener(IPAddress.Loopback, 0);
		server.Start();
		var sending = Ntfy.SendAsync(
			new(new($"http://{server.LocalEndpoint}/topic"), "secret"), "Café is out of date", Ct);

		using var client = await server.AcceptTcpClientAsync(Ct);
		var stream = client.GetStream();
		var sent = "";
		var buffer = new byte[4096];
		while (!sent.EndsWith("date", StringComparison.Ordinal))
		{
			var length = await stream.ReadAtLeastAsync(buffer, 1, cancellationToken: Ct);
			sent += Encoding.UTF8.GetString(buffer, 0, length);
		}

		await stream.WriteAsync(
			Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"), Ct);
		return (await sending, sent);
	}
}

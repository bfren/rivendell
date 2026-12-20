// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Domain;

/// <summary>
/// Reading home's current address, and putting it in the records that follow it (design §5.1).
/// </summary>
public static class HomeIp
{
	/// <summary>
	/// The DDNS source of a record that follows home's address, the only one there is.
	/// </summary>
	public const string Source =
		"home";

	// what IANA lists as not reachable from everywhere, with multicast and the reserved addresses above it
	private static readonly ImmutableArray<IPNetwork> NotPublic =
		[
			IPNetwork.Parse("0.0.0.0/8"),
			IPNetwork.Parse("10.0.0.0/8"),
			IPNetwork.Parse("100.64.0.0/10"), // shared by an ISP's customers (CGNAT)
			IPNetwork.Parse("127.0.0.0/8"),
			IPNetwork.Parse("169.254.0.0/16"),
			IPNetwork.Parse("172.16.0.0/12"),
			IPNetwork.Parse("192.0.0.0/24"),
			IPNetwork.Parse("192.0.2.0/24"),
			IPNetwork.Parse("192.168.0.0/16"),
			IPNetwork.Parse("198.18.0.0/15"),
			IPNetwork.Parse("198.51.100.0/24"),
			IPNetwork.Parse("203.0.113.0/24"),
			IPNetwork.Parse("224.0.0.0/3"),
		];

	/// <summary>
	/// Read home's address from what the relay answers: the output of <c>wg show … endpoints</c>, which is one line
	/// with home's public key, a tab, and the address and port its tunnel comes from.
	/// </summary>
	/// <param name="endpoints">The answer.</param>
	/// <returns>
	/// The IPv4 address, or a failure if there is not exactly one or it isn't public, which would mean that something
	/// between home and the relay had hidden the real one.
	/// </returns>
	public static Result<IPAddress> Read(string endpoints) =>
		endpoints.TrimEnd().Split('\t') is [_, var endpoint]
		&& endpoint.Split(':') is [var ip, _]
		&& RDataText.Parse("A", ip) is Ok<RData>(A(var address))
			? NotPublic.Any(x => x.Contains(address))
				? R.Fail("The relay sees home at {Address}, which is not a public address", address)
					.WithKind(FailureKind.Unavailable)
				: address
			: R.Fail("The relay did not say which IPv4 address home has").WithKind(FailureKind.Unavailable);

	/// <summary>
	/// Check whether a zone has a record that should hold home's address and doesn't.
	/// </summary>
	/// <param name="zone">The zone.</param>
	/// <param name="address">Home's IPv4 address.</param>
	/// <returns>Whether <see cref="Update"/> would change it.</returns>
	public static bool IsOutOfDate(Zone zone, IPAddress address) =>
		zone.Records.Any(x => IsOutOfDate(x, address));

	/// <summary>
	/// Put home's address in every A record that follows it. AAAA records are left alone, because the relay sees only
	/// the IPv4 address.
	/// </summary>
	/// <param name="zone">The zone.</param>
	/// <param name="address">Home's IPv4 address.</param>
	/// <returns>The zone.</returns>
	public static Zone Update(Zone zone, IPAddress address) =>
		zone with
		{
			Records =
				[.. zone.Records.Select(x => IsOutOfDate(x, address) ? x with { Data = new A(address) } : x)],
		};

	private static bool IsOutOfDate(Record record, IPAddress address) =>
		record.Data is A(var current) && record.Ddns.IsSomeAnd(x => x == Source) && !current.Equals(address);
}

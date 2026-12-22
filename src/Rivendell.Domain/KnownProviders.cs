// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;

namespace Rivendell.Domain;

/// <summary>
/// The providers that Rivendell has the details of (#69), as seen to work with a real zone on 22 December 2026.
/// </summary>
public static class KnownProviders
{
	/// <summary>
	/// Gets each of them, not saved yet.
	/// </summary>
	public static ImmutableArray<Provider> All { get; } =
		[
			Create(
				ProviderKind.Hetzner,
				"Hetzner",
				["ns1.first-ns.de", "robotns2.second-ns.de", "robotns3.second-ns.com"],
				["213.239.242.238", "213.133.100.103", "193.47.99.3"],
				transfers: ["213.239.242.238", "213.133.100.103", "193.47.99.3"],
				notifies: ["213.239.242.238", "213.133.100.103", "193.47.99.3"]),
			Create(
				ProviderKind.HurricaneElectric,
				"Hurricane Electric",
				["ns1.he.net", "ns2.he.net", "ns3.he.net", "ns4.he.net", "ns5.he.net"],
				["216.218.130.2", "216.218.131.2", "216.218.132.2", "216.66.1.2", "216.66.80.18"],
				transfers: ["216.218.133.2"], // slave.dns.he.net
				notifies: ["216.218.130.2"]),
		];

	private static Provider Create(
		ProviderKind kind,
		string name,
		string[] nameservers,
		string[] addresses,
		string[] transfers,
		string[] notifies)
	{
		return new(
			Id: 0,
			kind,
			name,
			[.. nameservers.Select(x => DomainName.Parse(x).Unwrap())],
			Parse(addresses),
			Parse(transfers),
			Parse(notifies));

		static ImmutableArray<IPAddress> Parse(string[] items) =>
			[.. items.Select(IPAddress.Parse)];
	}
}

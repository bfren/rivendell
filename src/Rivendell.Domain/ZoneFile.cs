// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Rivendell.Domain;

/// <summary>
/// The zone file BIND reads, before signing.
/// </summary>
public static class ZoneFile
{
	/// <summary>
	/// The TTL of the NS records made from the providers, in seconds.
	/// </summary>
	public const uint ApexNsTtl =
		86400;

	/// <summary>
	/// Render a zone file. The same zone always gives the same text, whatever order its records are in, so
	/// snapshots show only real changes.
	/// </summary>
	/// <param name="zone">A zone that <see cref="ZoneRules.Validate"/> found no errors in.</param>
	/// <returns>The file, with LF line endings.</returns>
	/// <exception cref="InvalidOperationException">
	/// No provider has a nameserver to publish, which validation rejects.
	/// </exception>
	public static string Render(Zone zone)
	{
		var nameservers = Nameservers(zone);

		// the MNAME is a public nameserver, never the hidden primary
		var header = string.Create(
			CultureInfo.InvariantCulture,
			$"""
            $ORIGIN {zone.Name}
            $TTL {zone.DefaultTtl}
            @ IN SOA {nameservers.First()} {zone.Soa.Rname} (
                {zone.Serial} ; serial
                {zone.Soa.Refresh} ; refresh
                {zone.Soa.Retry} ; retry
                {zone.Soa.Expire} ; expire
                {zone.Soa.Minimum} ) ; negative-cache TTL
            """).ReplaceLineEndings("\n");

		// ordinal, because the default order depends on the machine's culture
		var lines = zone.Records
			.Select(r => (r.Name, r.Ttl, Type: RDataText.TypeOf(r.Data), Data: RDataText.Render(r.Data)))
			.OrderBy(r => r.Name.Value, StringComparer.Ordinal)
			.ThenBy(r => r.Type, StringComparer.Ordinal)
			.ThenBy(r => r.Data, StringComparer.Ordinal)
			.Select(r => Line(r.Name, r.Ttl, r.Type, r.Data));

		return new StringBuilder(header)
			.Append('\n')
			.AppendJoin("", nameservers.Select(ns => Line(OwnerName.Apex, ApexNsTtl, "NS", ns.Value)))
			.AppendJoin("", lines)
			.ToString();
	}

	/// <summary>
	/// Return the nameservers to publish for a zone, which the registrar must list too.
	/// </summary>
	/// <param name="zone">The zone.</param>
	/// <returns>Its providers' nameservers, in order, without duplicates and those that the zone leaves out.</returns>
	public static ImmutableArray<DomainName> Nameservers(Zone zone) =>
		[.. zone.Providers.SelectMany(p => p.Nameservers).Distinct()];

	private static string Line(OwnerName name, uint ttl, string type, string data) =>
		string.Create(CultureInfo.InvariantCulture, $"{name} {ttl} IN {type} {data}\n");
}

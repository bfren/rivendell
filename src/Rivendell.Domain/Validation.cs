// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Wrap;

namespace Rivendell.Domain;

/// <summary>
/// Everything found by <see cref="ZoneRules.Validate"/>. Not a <c>Result</c>, which carries a single failure: the
/// editor needs every problem at once, plus the warnings (#5).
/// </summary>
/// <param name="Errors">Problems that block publishing.</param>
/// <param name="Warnings">Problems to show, but allow.</param>
public sealed record Validation(ImmutableArray<Problem> Errors, ImmutableArray<Problem> Warnings);

/// <summary>
/// One thing wrong with a zone.
/// </summary>
/// <param name="RecordId">The record, or <c>None</c> if the problem is with the whole zone.</param>
/// <param name="Field">The field, one of <see cref="ProblemField"/>.</param>
/// <param name="Message">What is wrong, for people to read.</param>
public sealed record Problem(Maybe<long> RecordId, string Field, string Message);

/// <summary>
/// The fields a <see cref="Problem"/> can be about.
/// </summary>
public static class ProblemField
{
	/// <summary>A record's name, or the zone's if the problem has no record.</summary>
	public const string Name = "name";

	/// <summary>A record's TTL.</summary>
	public const string Ttl = "ttl";

	/// <summary>A record's data.</summary>
	public const string Data = "data";

	/// <summary>A record's DDNS source.</summary>
	public const string Ddns = "ddns";

	/// <summary>The zone's default TTL.</summary>
	public const string DefaultTtl = "default-ttl";

	/// <summary>The contact in the zone's SOA.</summary>
	public const string Contact = "contact";

	/// <summary>How often the secondaries check for changes.</summary>
	public const string Refresh = "refresh";

	/// <summary>How long the secondaries wait after a check that failed.</summary>
	public const string Retry = "retry";

	/// <summary>How long the secondaries serve the zone without a successful check.</summary>
	public const string Expire = "expire";

	/// <summary>The zone's negative-cache TTL.</summary>
	public const string NegativeTtl = "negative-ttl";

	/// <summary>The zone file that a zone is imported from.</summary>
	public const string Text = "text";

	/// <summary>The zone's providers.</summary>
	public const string Providers = "providers";

	/// <summary>The names of a provider's nameservers, or those that a zone publishes.</summary>
	public const string Nameservers = "nameservers";

	/// <summary>The addresses of a provider's nameservers.</summary>
	public const string NsAddresses = "ns-addresses";

	/// <summary>The addresses that a provider transfers from.</summary>
	public const string TransferIps = "transfer-ips";

	/// <summary>The name of the TSIG key of a zone at a provider.</summary>
	public const string TsigKey = "tsig-key";
}

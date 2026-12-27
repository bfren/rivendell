// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Wrap;

namespace Rivendell.Domain;

/// <summary>
/// A zone, with everything needed to validate and render it.
/// </summary>
/// <param name="Id">The database ID, or 0 for a zone that has not been saved.</param>
/// <param name="Name">The zone name.</param>
/// <param name="Serial">The serial to publish (see <see cref="Domain.Serial.Next"/>).</param>
/// <param name="DefaultTtl">The TTL for new records, one of <see cref="RecordTtl.Allowed"/>.</param>
/// <param name="Soa">The SOA timers and contact.</param>
/// <param name="Dnssec">Where the zone is in the DNSSEC lifecycle.</param>
/// <param name="Providers">
/// The secondaries that serve the zone. The first nameserver that is published is the MNAME.
/// </param>
/// <param name="Records">The records, without the generated SOA and apex NS.</param>
public sealed record Zone(
	long Id,
	DomainName Name,
	uint Serial,
	uint DefaultTtl,
	Soa Soa,
	DnssecState Dnssec,
	ImmutableArray<ZoneProvider> Providers,
	ImmutableArray<Record> Records);

/// <summary>
/// One record.
/// </summary>
/// <param name="Id">
/// The database ID. Give each record that has not been saved its own negative number, so that a
/// <see cref="Problem"/> can be traced to it.
/// </param>
/// <param name="Name">The name it belongs to.</param>
/// <param name="Ttl">The TTL in seconds, one of <see cref="RecordTtl.Allowed"/>.</param>
/// <param name="Data">The type and data.</param>
/// <param name="Ddns">The DDNS source that keeps the address up to date, such as <c>home</c> (A and AAAA only).</param>
/// <param name="Comment">A note for people. It is never published.</param>
public sealed record Record(
	long Id,
	OwnerName Name,
	uint Ttl,
	RData Data,
	Maybe<string> Ddns,
	Maybe<string> Comment);

/// <summary>
/// The parts of the SOA record that are set per zone, with times in seconds.
/// </summary>
/// <param name="Rname">The contact, as a name: <c>hostmaster.example.com.</c>.</param>
/// <param name="Refresh">How often secondaries check for changes.</param>
/// <param name="Retry">How soon they try again after a failed check.</param>
/// <param name="Expire">How long they keep serving without reaching the primary.</param>
/// <param name="Minimum">How long resolvers cache that a name does not exist.</param>
public sealed record Soa(DomainName Rname, uint Refresh, uint Retry, uint Expire, uint Minimum);

/// <summary>
/// An external secondary service.
/// </summary>
/// <param name="Id">The database ID, or 0 for a provider that has not been saved.</param>
/// <param name="Kind">Which provider it is, if it is one that Rivendell knows.</param>
/// <param name="Name">The name shown to people.</param>
/// <param name="NsNames">Its nameservers. A zone can leave some out of its NS records.</param>
/// <param name="NsAddresses">The addresses of those nameservers, for status checks.</param>
/// <param name="TransferIps">
/// The addresses it transfers from, or none if they are the same as <paramref name="NsAddresses"/>. They are in
/// <c>zones.conf</c> only if it doesn't support TSIG, because any other provider is let in only by key.
/// </param>
/// <param name="NotifyIps">
/// The addresses to notify of changes, or none if they are the same as <paramref name="NsAddresses"/>.
/// </param>
/// <param name="SupportsTsig">
/// Whether it copies zones with a key. If not, it is let in by its address alone, which whoever controls the remote can
/// forge, so it must be chosen and never assumed (#215).
/// </param>
public sealed record Provider(
	long Id,
	ProviderKind Kind,
	string Name,
	ImmutableArray<DomainName> NsNames,
	ImmutableArray<IPAddress> NsAddresses,
	ImmutableArray<IPAddress> TransferIps,
	ImmutableArray<IPAddress> NotifyIps,
	bool SupportsTsig = true)
{
	/// <summary>
	/// Gets the addresses that it transfers from.
	/// </summary>
	public ImmutableArray<IPAddress> TransfersFrom =>
		TransferIps.IsEmpty ? NsAddresses : TransferIps;

	/// <summary>
	/// Gets the addresses to notify of changes. An IPv6 address is used only if it was given for this, because home's
	/// BIND listens on IPv4 alone (#67).
	/// </summary>
	public ImmutableArray<IPAddress> Notifies =>
		NotifyIps.IsEmpty ? [.. NsAddresses.Where(x => x.AddressFamily == AddressFamily.InterNetwork)] : NotifyIps;
}

/// <summary>
/// Which provider it is. It decides what a new key is called, and what the zone's settings say to do there.
/// </summary>
public enum ProviderKind
{
	/// <summary>Any that Rivendell doesn't know.</summary>
	Other,

	/// <summary>Hetzner.</summary>
	Hetzner,

	/// <summary>Hurricane Electric.</summary>
	HurricaneElectric,

	/// <summary>1984.</summary>
	NineteenEightyFour,

	/// <summary>FreeDNS, at afraid.org.</summary>
	Afraid,
}

/// <summary>
/// A provider that serves a zone, with the key that it copies that zone with.
/// </summary>
/// <param name="Provider">The provider.</param>
/// <param name="Key">
/// The key. A provider can have a different one for each zone (#69). It is <see cref="TsigKey.NotMade"/> if the
/// provider doesn't support TSIG.
/// </param>
public sealed record ZoneProvider(Provider Provider, TsigKey Key)
{
	/// <summary>
	/// Gets the names of the nameservers to leave out of the zone's NS records, because some registrars list only a
	/// few. These are kept, and not those to publish, so that one the provider adds later is published (#249).
	/// </summary>
	public ImmutableArray<DomainName> Omitted { get; init; } =
		[];

	/// <summary>
	/// Gets the provider's nameservers to publish as the zone's NS records.
	/// </summary>
	public ImmutableArray<DomainName> Nameservers =>
		[.. Provider.NsNames.Except(Omitted)];
}

/// <summary>
/// Where a zone is in the DNSSEC lifecycle (#122).
/// </summary>
public enum DnssecState
{
	/// <summary>Not signed.</summary>
	Off,

	/// <summary>Signed, but not yet by every provider.</summary>
	Signing,

	/// <summary>Signed everywhere, waiting for the DS at the parent.</summary>
	AwaitingDs,

	/// <summary>Signed, with a matching DS at the parent.</summary>
	Secure,

	/// <summary>
	/// Signatures are being removed. Enter this state only once the DS has gone from the parent and its TTL has
	/// passed: before that, resolvers would treat the zone as bogus.
	/// </summary>
	Unsigning,
}

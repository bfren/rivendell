// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net.Sockets;
using Wrap;

namespace Rivendell.Domain;

/// <summary>
/// The rules a zone must follow before it is published.
/// </summary>
public static class ZoneRules
{
	// when BIND renews signatures (signatures-refresh in named.conf): expire must not be longer, or a secondary
	// that has lost contact could still be serving when they run out
	private const uint MaxExpire =
		30 * 24 * 60 * 60;

	// a secondary must not be able to contact home constantly
	private const uint MinRefreshAndRetry =
		5 * 60;

	// a new record can seem missing for this long to anyone who looked it up too early
	private const uint MaxNegativeTtl =
		24 * 60 * 60;

	private const uint MinNegativeTtl =
		60;

	// the key that controls BIND, which named.conf defines
	private const string ControlKey =
		"rndc-key";

	private const string HostNameRule =
		"must use only letters, digits and hyphens, with no hyphen at either end of a part";

	/// <summary>
	/// Check a zone against every rule. <c>named-checkzone</c> still has the final say on the rendered file.
	/// </summary>
	/// <param name="zone">The zone, with any change already applied.</param>
	/// <returns>Every problem found. The zone can be rendered and published if there are no errors.</returns>
	public static Validation Validate(Zone zone)
	{
		var names = zone.Records.ToLookup(r => r.Name.In(zone.Name), r => r.Data);

		return new(
			Errors:
			[
				.. ZoneNameErrors(zone.Name),
				.. NameserverErrors(zone),
				.. zone.Providers.SelectMany(p => ProviderErrors(p.Provider)).Select(x => x with { Field = ProblemField.Providers }),
				.. KeyErrors(zone),
				.. DefaultTtlErrors(zone),
				.. SoaErrors(zone.Soa),
				.. zone.Records.SelectMany(r => RecordErrors(r, zone.Name)),
				.. CnameErrors(zone.Records),
				.. NullMxErrors(zone.Records),
				.. MixedTtlErrors(zone.Records),
				.. DuplicateErrors(zone.Records),
				.. DdnsErrors(zone.Records),
			],
			Warnings:
			[
				.. zone.Records.SelectMany(r => RecordWarnings(r, r.Name.In(zone.Name), names)),
			]);
	}

	/// <summary>
	/// Check a provider's own details. <see cref="Validate"/> checks them too, but only for a zone that uses it.
	/// </summary>
	/// <param name="provider">The provider.</param>
	/// <returns>Every error found.</returns>
	public static ImmutableArray<Problem> ValidateProvider(Provider provider) =>
		[.. ProviderErrors(provider)];

	private static IEnumerable<Problem> ZoneNameErrors(DomainName name)
	{
		// the root is a valid name only because MX and SRV use it as a target
		if (name == DomainName.Root)
		{
			yield return new(M.None, ProblemField.Name, "The zone must have a name, not '.'");
		}

		// BIND's tools would read the name as their options: named-checkzone passes a zone called -h.example without
		// reading its file (#156)
		if (name.Value.StartsWith('-'))
		{
			yield return new(M.None, ProblemField.Name, "The zone's name can't start with a hyphen");
		}
	}

	private static IEnumerable<Problem> NameserverErrors(Zone zone)
	{
		if (!zone.Providers.Any(p => p.Provider.NsNames.Length > 0))
		{
			yield return new(M.None, ProblemField.Providers, "Choose at least one provider with a nameserver");
		}
		else if (ZoneFile.Nameservers(zone).IsEmpty)
		{
			// this can be shown on a provider's form too, so it names the zone
			yield return new(
				M.None,
				ProblemField.Nameservers,
				$"At least one nameserver must be ticked in the settings of {zone.Name.Value.TrimEnd('.')}");
		}
	}

	private static IEnumerable<Problem> ProviderErrors(Provider provider)
	{
		if (provider.NsNames.Any(ns => ns == DomainName.Root || !Label.IsHostName(ns.Value)))
		{
			yield return new(
				M.None, ProblemField.Nameservers, $"The name of each nameserver of {provider.Name} {HostNameRule}");
		}

		// without a key, nothing else lets it in, and neither the relay nor home's BIND has IPv6 (#215)
		if (!provider.SupportsTsig
			&& !provider.TransfersFrom.Any(x => x.AddressFamily == AddressFamily.InterNetwork))
		{
			yield return new(
				M.None,
				provider.TransferIps.IsEmpty ? ProblemField.NsAddresses : ProblemField.TransferIps,
				$"{provider.Name} doesn't support TSIG, so it needs an IPv4 address to transfer from");
		}
	}

	private static IEnumerable<Problem> KeyErrors(Zone zone)
	{
		foreach (var (provider, key) in zone.Providers)
		{
			// a key that isn't made yet lets nobody in, and publishing makes it: an import is checked before that
			if (key != TsigKey.NotMade && KeyNameProblem(key.Name) is { Length: > 0 } problem)
			{
				yield return new(M.None, ProblemField.Providers, $"The TSIG key for {provider.Name} {problem}");
			}
		}

		if (zone.Providers.GroupBy(p => p.Key.Name, StringComparer.OrdinalIgnoreCase) // as BIND compares them
			.Any(x => x.Select(p => p.Key.Secret).Distinct().Count() > 1))
		{
			yield return new(
				M.None, ProblemField.Providers, "The keys for two of these providers would have the same name");
		}
	}

	private static string KeyNameProblem(string name) =>
		name switch
		{
			// it is written into zones.conf, so it must not be able to close the quotes around it
			_ when name.Length > DomainName.MaxLength || !name.Split('.').All(Label.IsValid) =>
				"has a name that is not valid",
			_ when name.Equals(ControlKey, StringComparison.OrdinalIgnoreCase) =>
				$"can't be called {ControlKey}, because that is the key that controls BIND",
			_ => "",
		};

	private static IEnumerable<Problem> DefaultTtlErrors(Zone zone)
	{
		if (!RecordTtl.Allowed.Contains(zone.DefaultTtl))
		{
			yield return new(M.None, ProblemField.DefaultTtl, "Choose one of the listed TTLs");
		}
	}

	private static IEnumerable<Problem> SoaErrors(Soa soa)
	{
		// the first label is the part before the @ of an email address, so only the rest is a host
		var host = soa.Rname.Value[(soa.Rname.Value.IndexOf('.') + 1)..];
		if (host.Length == 0 || !Label.IsHostName(host))
		{
			yield return new(M.None, ProblemField.Contact, $"The domain of the contact {HostNameRule}");
		}

		if (soa.Refresh < MinRefreshAndRetry)
		{
			yield return new(M.None, ProblemField.Refresh, "Refresh must be at least 5 minutes");
		}

		if (soa.Retry < MinRefreshAndRetry)
		{
			yield return new(M.None, ProblemField.Retry, "Retry must be at least 5 minutes");
		}

		if (soa.Minimum is < MinNegativeTtl or > MaxNegativeTtl)
		{
			yield return new(
				M.None, ProblemField.NegativeTtl, "The negative-cache TTL must be from 1 minute to 1 day");
		}

		if (soa.Expire > MaxExpire || soa.Expire <= (ulong)soa.Refresh + soa.Retry)
		{
			yield return new(
				M.None,
				ProblemField.Expire,
				"Expire must be longer than refresh and retry together, and at most 30 days");
		}
	}

	private static IEnumerable<Problem> RecordErrors(Record record, DomainName zone)
	{
		if (record.Name.In(zone).Length - 1 > DomainName.MaxLength)
		{
			yield return About(record, ProblemField.Name, "The name is too long once the zone name is added");
		}

		if (record.Data is A or Aaaa or Mx && !Label.IsHostName(record.Name.In(zone)))
		{
			yield return About(
				record, ProblemField.Name, $"The name of an A, AAAA or MX record {HostNameRule}");
		}

		if (!Label.IsHostName(TargetHost(record.Data)))
		{
			yield return About(record, ProblemField.Data, $"The target {HostNameRule}");
		}

		if (!RecordTtl.Allowed.Contains(record.Ttl))
		{
			yield return About(record, ProblemField.Ttl, "Choose one of the listed TTLs");
		}

		// data that doesn't survive being written and read back would not be what is published
		var type = RDataText.TypeOf(record.Data);
		var problem = RDataText.Parse(type, RDataText.Render(record.Data)) switch
		{
			Ok<RData>(var same) when same == record.Data => string.Empty,
			Ok<RData> => $"This is not valid data for a record of type {type}",
			Failure f => f.ToString(),
		};
		if (problem.Length > 0)
		{
			yield return About(record, ProblemField.Data, problem);
		}

		if (record.Ddns is Some<string> && record.Data is not (A or Aaaa))
		{
			yield return About(record, ProblemField.Ddns, "Only A and AAAA records can use DDNS");
		}

		if (record.Data is Ns && record.Name == OwnerName.Apex)
		{
			yield return About(
				record, ProblemField.Name, "The zone's own nameservers come from its providers");
		}

		if (record.Data is Cname && record.Name == OwnerName.Apex)
		{
			yield return About(record, ProblemField.Name, "The zone itself can't be a CNAME");
		}

		if (record.Data is Cname(var target) && target == DomainName.Root
			|| record.Data is Ns(var host) && host == DomainName.Root)
		{
			yield return About(record, ProblemField.Data, "The target must be a name, not '.'");
		}
	}

	private static IEnumerable<Problem> CnameErrors(ImmutableArray<Record> records) =>
		from set in records.GroupBy(r => r.Name)
		where set.Count() > 1 && set.Any(r => r.Data is Cname)
		from record in set
		select About(record, ProblemField.Name, "A CNAME must be the only record at its name");

	private static IEnumerable<Problem> NullMxErrors(ImmutableArray<Record> records) =>
		from set in records.Where(r => r.Data is Mx).GroupBy(r => r.Name)
		from record in set
		where record.Data is Mx(var preference, var exchange)
			&& exchange == DomainName.Root
			&& (preference != 0 || set.Count() > 1)
		select About(record, ProblemField.Data, "'.' means no mail, so it must be the only MX, with preference 0");

	private static IEnumerable<Problem> MixedTtlErrors(ImmutableArray<Record> records) =>
		from set in records.GroupBy(r => (r.Name, Type: RDataText.TypeOf(r.Data)))
		where set.Select(r => r.Ttl).Distinct().Count() > 1
		from record in set
		select About(
			record, ProblemField.Ttl, $"Every {set.Key.Type} record at {set.Key.Name} must have the same TTL");

	private static IEnumerable<Problem> DuplicateErrors(ImmutableArray<Record> records) =>
		from set in records.GroupBy(r => (r.Name, r.Data))
		from record in set.Skip(1)
		select About(record, ProblemField.Data, "There is already an identical record");

	// another could hold home's address, now or later, and the zone would then be refused at every update as having
	// duplicates (#37)
	private static IEnumerable<Problem> DdnsErrors(ImmutableArray<Record> records) =>
		from set in records.Where(r => r.Data is A).GroupBy(r => r.Name)
		where set.Count() > 1 && set.Any(r => r.Ddns is Some<string>)
		from record in set
		select About(record, ProblemField.Ddns, "An A record that uses DDNS must be the only one at its name");

	private static IEnumerable<Problem> RecordWarnings(
		Record record, string owner, ILookup<string, RData> names)
	{
		var target = TargetHost(record.Data);

		if (names[target].Any(d => d is Cname))
		{
			yield return About(
				record, ProblemField.Data, $"{target} is a CNAME, so some resolvers won't follow it (RFC 2181)");
		}

		// a nameserver inside the zone it serves can't be looked up without its address here
		if (record.Data is Ns
			&& (target == owner || target.EndsWith("." + owner, StringComparison.Ordinal))
			&& !names[target].Any(d => d is A or Aaaa))
		{
			yield return About(
				record, ProblemField.Data, $"{target} is inside the delegated zone, so it needs an address here");
		}
	}

	// the host a record points to, or the root for a type that doesn't point to a host
	private static string TargetHost(RData data) =>
		data switch
		{
			Mx(_, var exchange) => exchange.Value,
			Srv(_, _, _, var host) => host.Value,
			Ns(var host) => host.Value,
			A or Aaaa or Cname or Txt or Caa or Raw => DomainName.Root.Value,
		};

	private static Problem About(Record record, string field, string message) =>
		new(record.Id, field, message);
}

// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text;
using Wrap;
using Wrap.Extensions;
using Wrap.Linq;

namespace Rivendell.Domain;

/// <summary>
/// Record data in canonical presentation format, as stored in the database and written to zone files. Parsing what
/// was rendered always gives the same data back.
/// </summary>
public static class RDataText
{
	private const int MaxStringOctets =
		255;

	/// <summary>
	/// Return the record type, such as <c>MX</c>.
	/// </summary>
	/// <param name="data">The record data.</param>
	/// <returns>The type, in upper case.</returns>
	public static string TypeOf(RData data) =>
		data switch
		{
			A => "A",
			Aaaa => "AAAA",
			Cname => "CNAME",
			Mx => "MX",
			Txt => "TXT",
			Srv => "SRV",
			Caa => "CAA",
			Ns => "NS",
			Raw raw => raw.Type,
		};

	/// <summary>
	/// Render record data.
	/// </summary>
	/// <param name="data">The record data.</param>
	/// <returns>The data on one line, without the type.</returns>
	public static string Render(RData data) =>
		data switch
		{
			A(var address) => address.ToString(),
			Aaaa(var address) => address.ToString(),
			Cname(var target) => target.Value,
			Mx(var preference, var exchange) => Invariant($"{preference} {exchange.Value}"),
			Txt(var text) => RenderText(text),
			Srv(var priority, var weight, var port, var target) =>
				Invariant($"{priority} {weight} {port} {target.Value}"),
			Caa(var flags, var tag, var value) =>
				Invariant($"{flags} {tag} {RDataToken.Quote(Encoding.UTF8.GetBytes(value))}"),
			Ns(var host) => host.Value,
			Raw raw => raw.Text,
		};

	/// <summary>
	/// Parse record data. Names must be absolute, with a trailing dot: use <see cref="DomainName.ParseTarget"/> first
	/// for a name that a person typed.
	/// </summary>
	/// <param name="type">The record type, in any case.</param>
	/// <param name="text">The data in presentation format, on one line.</param>
	/// <returns>
	/// The data, or a failure if it is not valid for its type. A type with no record of its own gives
	/// <see cref="Raw"/>, as does CAA with a tag that has no guided fields.
	/// </returns>
	public static Result<RData> Parse(string type, string text)
	{
		// trim before splitting, so that the text kept in a Raw is exactly the text that was checked
		var trimmed = text.Trim();
		return RDataToken.Split(trimmed).Bind(fields => Parse(type.Trim().ToUpperInvariant(), trimmed, fields));
	}

	/// <summary>
	/// Return whether BIND adds records of a type when it signs a zone.
	/// </summary>
	/// <param name="type">The record type, in upper case.</param>
	/// <returns>True if it does.</returns>
	internal static bool IsFromSigning(string type) =>
		type is "DNSKEY" or "RRSIG" or "NSEC" or "NSEC3" or "NSEC3PARAM" or "CDS" or "CDNSKEY";

	private static Result<RData> Parse(string type, string text, ImmutableArray<RDataToken> fields) =>
		(type, fields) switch
		{
			("A", [var address]) =>
				from x in Address(address, AddressFamily.InterNetwork) select (RData)new A(x),
			("AAAA", [var address]) =>
				from x in Address(address, AddressFamily.InterNetworkV6) select (RData)new Aaaa(x),
			("CNAME", [var target]) =>
				from x in Name(target) select (RData)new Cname(x),
			("NS", [var host]) =>
				from x in Name(host) select (RData)new Ns(x),
			("MX", [var preference, var exchange]) =>
				from p in Number<ushort>(preference)
				from x in Name(exchange)
				select (RData)new Mx(p, x),
			("SRV", [var priority, var weight, var port, var target]) =>
				from p in Number<ushort>(priority)
				from w in Number<ushort>(weight)
				from o in Number<ushort>(port)
				from x in Name(target)
				select (RData)new Srv(p, w, o, x),
			("TXT", [_, ..]) =>
				from x in RDataToken.ToText(string.Concat(fields.Select(f => f.Octets))) select (RData)new Txt(x),
			("CAA", [var flags, var tag, var value]) =>
				ParseCaa(text, flags, tag.Octets.ToLowerInvariant(), value),
			("SOA", _) =>
				Invalid("The SOA record is generated, so it can't be a record in the zone"),
			_ when IsFromSigning(type) =>
				Invalid("{Type} records are generated when the zone is signed", type),
			("A" or "AAAA" or "CNAME" or "NS" or "MX" or "SRV" or "TXT" or "CAA", _) =>
				Invalid("'{Text}' has the wrong number of fields for a record of type {Type}", text, type),
			(_, []) =>
				Invalid("A record of type {Type} needs some data", type),
			_ when IsNumberOfTypeWithRules(type) =>
				Invalid("Use the name of the type, not {Type}", type),
			_ when IsType(type) =>
				new Raw(type, text),
			_ =>
				Invalid("'{Type}' is not a record type", type),
		};

	private static Result<RData> ParseCaa(string text, RDataToken flags, string tag, RDataToken value) =>
		tag is "issue" or "issuewild" or "iodef"
			? from known in Number<byte>(flags)
				  .Filter(f => f is 0 or 128, f => Invalid("CAA flags must be 0 or 128, not {Flags}", f))
			  from v in RDataToken.ToText(value.Octets)
			  select (RData)new Caa(known, tag, v)
			: new Raw("CAA", text);

	private static string RenderText(string text) =>
		text.Length == 0
			? "\"\""
			: string.Join(' ', Encoding.UTF8.GetBytes(text).Chunk(MaxStringOctets).Select(x => RDataToken.Quote(x)));

	private static Result<IPAddress> Address(RDataToken field, AddressFamily family) =>
		(field.IsPlain ? field.Octets.Split('/') : []) switch
		{
			[var text] when ParseAddress(text, family) is Some<IPAddress>(var address) =>
				address,
			// not read as the address before the slash, which is often the network's own and not a server's (#267)
			[var text, var size] when ParseAddress(text, family) is Some<IPAddress> && IsNetworkSize(size, family) =>
				Invalid(
					"'{Address}' covers a whole network. Enter one address from it, without the /{Size}",
					field.Octets,
					size),
			_ =>
				Invalid(
					"'{Address}' is not an {Family} address",
					field.Octets,
					family == AddressFamily.InterNetwork ? "IPv4" : "IPv6"),
		};

	// IPAddress also accepts short forms, octal and scopes: '010.0.0.1' is 8.0.0.1, and '1' is 0.0.0.1
	private static Maybe<IPAddress> ParseAddress(string text, AddressFamily family) =>
		IPAddress.TryParse(text, out var address)
		&& address.AddressFamily == family
		&& (family == AddressFamily.InterNetworkV6
			? text.All(c => char.IsAsciiHexDigit(c) || c is ':' or '.')
			: address.ToString() == text)
			? address
			: M.None;

	private static bool IsNetworkSize(string text, AddressFamily family) =>
		byte.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var size)
		&& size <= (family == AddressFamily.InterNetwork ? 32 : 128);

	// an escaped dot is part of a label, but looks like any other dot once unescaped, so refuse escapes
	private static Result<DomainName> Name(RDataToken field) =>
		field.IsPlain && field.Octets.EndsWith('.')
			? DomainName.Parse(field.Octets)
			: Invalid("'{Name}' must be a complete name ending in a dot", field.Octets);

	private static Result<T> Number<T>(RDataToken field)
		where T : struct, IBinaryInteger<T>, IMinMaxValue<T> =>
		field.IsPlain && T.TryParse(field.Octets, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
			? number
			: Invalid("'{Number}' is not a whole number from 0 to {Max}", field.Octets, T.MaxValue);

	// BIND reads TYPE2 as NS (RFC 3597), so as a Raw it would get round the rules for NS
	private static bool IsNumberOfTypeWithRules(string type) =>
		type.StartsWith("TYPE", StringComparison.Ordinal)
		&& ushort.TryParse(type.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
		&& number is 1 or 2 or 5 or 6 or 15 or 16 or 28 or 33 or 257 // A NS CNAME SOA MX TXT AAAA SRV CAA
			or 46 or 47 or 48 or 50 or 51 or 59 or 60; // RRSIG NSEC DNSKEY NSEC3 NSEC3PARAM CDS CDNSKEY

	private static bool IsType(string type) =>
		char.IsAsciiLetterUpper(type.FirstOrDefault())
		&& type.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '-');

	private static string Invariant(FormattableString text) =>
		FormattableString.Invariant(text);

	private static Failure Invalid(string message, params object?[] args) =>
		R.Fail(message, args).WithKind(FailureKind.Invalid);
}

// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;

namespace Rivendell.Domain;

/// <summary>
/// The data of one record. Parse and render it with <see cref="RDataText"/>.
/// </summary>
public closed record RData;

/// <summary>
/// An IPv4 address.
/// </summary>
/// <param name="Address">The address.</param>
public sealed record A(IPAddress Address) : RData;

/// <summary>
/// An IPv6 address.
/// </summary>
/// <param name="Address">The address.</param>
public sealed record Aaaa(IPAddress Address) : RData;

/// <summary>
/// An alias for another name.
/// </summary>
/// <param name="Target">The name it stands for.</param>
public sealed record Cname(DomainName Target) : RData;

/// <summary>
/// A mail server.
/// </summary>
/// <param name="Preference">Lower values are tried first.</param>
/// <param name="Exchange">The mail server, or <see cref="DomainName.Root"/> for no mail (RFC 7505).</param>
public sealed record Mx(ushort Preference, DomainName Exchange) : RData;

/// <summary>
/// Text of any length. It is split into strings of 255 octets only when rendered.
/// </summary>
/// <param name="Text">The whole text.</param>
public sealed record Txt(string Text) : RData;

/// <summary>
/// The location of a service.
/// </summary>
/// <param name="Priority">Lower values are tried first.</param>
/// <param name="Weight">The share of traffic among equal priorities.</param>
/// <param name="Port">The port.</param>
/// <param name="Target">The host, or <see cref="DomainName.Root"/> for no service (RFC 2782).</param>
public sealed record Srv(ushort Priority, ushort Weight, ushort Port, DomainName Target) : RData;

/// <summary>
/// Which certificate authorities may issue certificates. Only the tags with guided fields in the editor use this
/// type: the others are <see cref="Raw"/>.
/// </summary>
/// <param name="Flags">0, or 128 for critical.</param>
/// <param name="Tag"><c>issue</c>, <c>issuewild</c> or <c>iodef</c>.</param>
/// <param name="Value">The authority, or where to report problems.</param>
public sealed record Caa(byte Flags, string Tag, string Value) : RData;

/// <summary>
/// A nameserver for a delegation below the apex. The zone's own nameservers come from its providers.
/// </summary>
/// <param name="Host">The nameserver.</param>
public sealed record Ns(DomainName Host) : RData;

/// <summary>
/// A record of any other type (TLSA, SSHFP, HTTPS…), kept as text and checked only by <c>named-checkzone</c>.
/// </summary>
/// <param name="Type">The type, in upper case.</param>
/// <param name="Text">The data in presentation format, on one line.</param>
public sealed record Raw(string Type, string Text) : RData;

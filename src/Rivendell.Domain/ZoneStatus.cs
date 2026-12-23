// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Domain;

/// <summary>
/// What a status check found.
/// </summary>
public enum Mark
{
	/// <summary>It could not be checked, or has not been yet.</summary>
	Unknown,

	/// <summary>It is as it should be.</summary>
	Same,

	/// <summary>It differs.</summary>
	Different,

	/// <summary>The server answered, but does not serve the zone.</summary>
	NotServed,
}

/// <summary>
/// Compares what servers and the registrar say about a zone with what Rivendell publishes.
/// </summary>
/// <remarks>
/// A serial that was looked up is a failure if the server gave no answer, or <c>None</c> if it answered but does not
/// serve the zone.
/// </remarks>
public static class ZoneStatus
{
	/// <summary>
	/// Compare the serial that home BIND serves with the saved one. It may be ahead, because signing raises it.
	/// </summary>
	/// <param name="served">The serial home BIND serves.</param>
	/// <param name="saved">The serial in the database.</param>
	/// <returns>Whether home BIND has loaded the latest change, or that it does not serve the zone.</returns>
	public static Mark Home(Result<Maybe<uint>> served, uint saved) =>
		served.Match(
			fFail: _ => Mark.Unknown,
			fOk: serial => serial.Match(
				fNone: () => Mark.NotServed,
				fSome: x => x >= saved ? Mark.Same : Mark.Different));

	/// <summary>
	/// Compare the serial that a provider's nameserver serves with the one home BIND serves.
	/// </summary>
	/// <param name="found">The serial the nameserver serves.</param>
	/// <param name="home">The serial home BIND serves.</param>
	/// <returns>
	/// Whether they are the same, or that the nameserver does not serve the zone, even if home could not be checked.
	/// </returns>
	public static Mark Nameserver(Result<Maybe<uint>> found, Result<Maybe<uint>> home) =>
		(found, home) switch
		{
			(Ok<Maybe<uint>>(None), _) => Mark.NotServed,
			(Ok<Maybe<uint>>(Some<uint>(var theirs)), Ok<Maybe<uint>>(Some<uint>(var ours))) =>
				theirs == ours ? Mark.Same : Mark.Different,
			_ => Mark.Unknown,
		};

	/// <summary>
	/// Combine the marks of several servers.
	/// </summary>
	/// <param name="marks">The marks.</param>
	/// <returns>
	/// The worst of them: not served, then different, then unknown, then the same. Unknown if there are none.
	/// </returns>
	public static Mark All(ImmutableArray<Mark> marks) =>
		marks.Contains(Mark.NotServed) ? Mark.NotServed
			: marks.Contains(Mark.Different) ? Mark.Different
			: marks.IsEmpty || marks.Contains(Mark.Unknown) ? Mark.Unknown
			: Mark.Same;

	/// <summary>
	/// Compare the nameservers that the parent zone lists with the ones Rivendell publishes.
	/// </summary>
	/// <param name="zone">The zone.</param>
	/// <param name="listed">The nameservers the parent lists for it, in any order.</param>
	/// <returns>Those to add at the registrar and those to remove. Both are empty if they match.</returns>
	public static (ImmutableArray<DomainName> Add, ImmutableArray<DomainName> Remove) Registrar(
		Zone zone,
		ImmutableArray<DomainName> listed)
	{
		var published = ZoneFile.Nameservers(zone);
		return ([.. published.Except(listed)], [.. listed.Except(published)]);
	}
}

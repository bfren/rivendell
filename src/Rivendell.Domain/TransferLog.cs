// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Domain;

/// <summary>
/// What BIND did when a provider asked it for something.
/// </summary>
public enum TransferOutcome
{
	/// <summary>The provider copied the whole zone.</summary>
	Copied,

	/// <summary>The provider asked for a zone without a key, or with a key that isn't for that zone.</summary>
	Denied,

	/// <summary>The provider used the name of a key that BIND doesn't have.</summary>
	UnknownKey,

	/// <summary>The provider used the wrong secret.</summary>
	WrongSecret,

	/// <summary>The provider's clock and home's are too far apart for a signature to be valid.</summary>
	WrongClock,
}

/// <summary>
/// One line of BIND's log about a provider.
/// </summary>
/// <param name="At">When it was written.</param>
/// <param name="From">The address that asked.</param>
/// <param name="Key">The name of the key it used, or an empty string if it used none.</param>
/// <param name="Zone">
/// The zone it asked for, or <c>None</c> if the key was the problem, because BIND doesn't say then.
/// </param>
/// <param name="Outcome">What BIND did.</param>
public sealed record TransferEntry(
	DateTimeOffset At,
	IPAddress From,
	string Key,
	Maybe<DomainName> Zone,
	TransferOutcome Outcome);

/// <summary>
/// Reads what BIND's log says about providers that copied a zone or were refused (#76). <c>./rv check</c> tells the same
/// cases apart, but reads the container's log.
/// </summary>
public static partial class TransferLog
{
	/// <summary>
	/// Parse the log that <c>named.conf</c> sends the <c>security</c> and <c>xfer-out</c> categories to.
	/// </summary>
	/// <param name="text">The log.</param>
	/// <returns>The lines that say that a zone was copied or a provider refused, in the same order.</returns>
	public static ImmutableArray<TransferEntry> Parse(string text) =>
		[.. text.Split('\n').FilterMap(ParseLine)];

	/// <summary>
	/// Find why a provider was last refused a zone.
	/// </summary>
	/// <remarks>
	/// A provider that is up to date has nothing to copy, so the log can't show that a problem was put right. Its
	/// refusals are all left out.
	/// <para>
	/// BIND names the zone only when it refuses a good key or none. An unknown key could be for any zone at that
	/// provider, and so could a wrong secret for a key that zones share, which only keys from before #69 do. Those are
	/// left out if another line is certainly about this zone, unless that is a copy made earlier with a key that has
	/// been replaced since.
	/// </para>
	/// </remarks>
	/// <param name="entries">The log, oldest first.</param>
	/// <param name="zone">The zone.</param>
	/// <param name="chosen">The provider, and the key that it should use for the zone.</param>
	/// <param name="shared">Whether another zone has a key with the same name.</param>
	/// <param name="current">
	/// Whether the provider is known to serve the zone as it is now. One that still uses a key that has been replaced
	/// goes on serving an old copy.
	/// </param>
	/// <returns>
	/// The refusal, or <c>None</c> if there was none, or the provider is up to date or has copied the zone since.
	/// </returns>
	public static Maybe<TransferEntry> LastRefusal(
		ImmutableArray<TransferEntry> entries,
		DomainName zone,
		ZoneProvider chosen,
		bool shared,
		bool current)
	{
		if (current)
		{
			return M.None;
		}

		var (provider, key) = chosen;
		var last = entries.LastOrNone(IsCertain);
		return last.Match(
			fNone: () => LastPossible(entries),
			fSome: x => x.Outcome != TransferOutcome.Copied ? x
				: IsOurs(x) ? M.None
				: LastPossible(entries[(entries.LastIndexOf(x) + 1)..]));

		Maybe<TransferEntry> LastPossible(ImmutableArray<TransferEntry> later) =>
			later.LastOrNone(IsPossible);

		bool IsCertain(TransferEntry entry) =>
			entry.Outcome switch
			{
				TransferOutcome.Copied => IsNamed(entry) && (IsOurs(entry) || IsTheirs(entry)),
				// if it is the right key, BIND had not been told about it yet
				TransferOutcome.Denied => IsNamed(entry) && IsTheirs(entry) && !IsOurs(entry),
				TransferOutcome.UnknownKey => false,
				TransferOutcome.WrongSecret or TransferOutcome.WrongClock => IsOurs(entry) && !shared,
				_ => throw new InvalidOperationException($"{entry.Outcome} is not an outcome."), // an enum is open
			};

		bool IsPossible(TransferEntry entry) =>
			entry.Outcome switch
			{
				TransferOutcome.UnknownKey => IsTheirs(entry) && !IsOurs(entry),
				TransferOutcome.WrongSecret or TransferOutcome.WrongClock => IsOurs(entry) && shared,
				TransferOutcome.Copied or TransferOutcome.Denied => false,
				_ => throw new InvalidOperationException($"{entry.Outcome} is not an outcome."), // an enum is open
			};

		bool IsNamed(TransferEntry entry) =>
			entry.Zone.IsSomeAnd(x => x == zone);

		// as BIND compares names. With no key, only the address says who asked
		bool IsOurs(TransferEntry entry) =>
			entry.Key.Equals(key.Name, StringComparison.OrdinalIgnoreCase)
			&& (provider.SupportsTsig || provider.TransfersFrom.Contains(entry.From));

		bool IsTheirs(TransferEntry entry) =>
			provider.TransfersFrom.Contains(entry.From) || provider.Notifies.Contains(entry.From);
	}

	private static Maybe<TransferEntry> ParseLine(string line)
	{
		var match = Line().Match(line);
		if (!match.Success
			|| !DateTimeOffset.TryParse(
				match.Groups["at"].ValueSpan, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
			|| !IPAddress.TryParse(match.Groups["from"].ValueSpan, out var from))
		{
			return M.None;
		}

		var zone = match.Groups["zone"];
		if (zone.Success)
		{
			return DomainName.Parse(zone.Value).ToMaybe().Map(name => new TransferEntry(
				at,
				from,
				match.Groups["key"].Value,
				name,
				match.Groups["ended"].Success ? TransferOutcome.Copied : TransferOutcome.Denied));
		}

		return Refused(match.Groups["why"].Value)
			.Map(why => new TransferEntry(at, from, match.Groups["bad"].Value, M.None, why));
	}

	private static Maybe<TransferOutcome> Refused(string code) =>
		code switch
		{
			"BADKEY" => TransferOutcome.UnknownKey,
			"BADSIG" => TransferOutcome.WrongSecret,
			"BADTIME" => TransferOutcome.WrongClock,
			_ => M.None,
		};

	// names in the log have no spaces, because BIND escapes them
	[GeneratedRegex(
		"""
		^(?<at>\S+)\ \S+\ client\ (@\S+\ )?(?<from>[^\s#]+)\#\d+(/key\ (?<key>\S+))?(\ \(\S*\))?:\ (
			request\ has\ invalid\ signature:\ TSIG\ (?<bad>\S+):\ tsig\ verify\ failure\ \((?<why>\w+)\)
			| zone\ transfer\ '(?<zone>\S+)/[AI]XFR/IN'\ denied
			| transfer\ of\ '(?<zone>\S+)/IN':\ (AXFR-style\ )?[AI]XFR\ (?<ended>ended):
		)
		""",
		RegexOptions.IgnorePatternWhitespace | RegexOptions.ExplicitCapture)]
	private static partial Regex Line();
}

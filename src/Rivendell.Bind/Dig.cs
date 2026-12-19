// Rivendell: DNS Zone Manager for BIND
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using Rivendell.Domain;
using Wrap;
using Wrap.Extensions;

namespace Rivendell.Bind;

/// <summary>
/// One record of an answer.
/// </summary>
/// <param name="Name">The name it belongs to, with its trailing dot.</param>
/// <param name="Type">The type.</param>
/// <param name="Data">The data.</param>
internal sealed record DigRecord(string Name, string Type, string Data);

/// <summary>
/// What a server answered.
/// </summary>
/// <param name="Status">The response code, such as <c>NOERROR</c>.</param>
/// <param name="Authoritative">Whether the server is responsible for the name, not only passing on an answer.</param>
/// <param name="Answer">The answer section.</param>
/// <param name="Authority">The authority section, which says who to ask instead if there is no answer.</param>
internal sealed record DigAnswer(
	string Status,
	bool Authoritative,
	ImmutableArray<DigRecord> Answer,
	ImmutableArray<DigRecord> Authority);

/// <summary>
/// Looks up what servers say about a zone, with <c>dig</c>.
/// </summary>
public static class Dig
{
	/// <summary>
	/// The port nameservers listen on.
	/// </summary>
	public const int Port =
		53;

	// enough to get past one that is down, without waiting for all 13 of .com's
	private const int MaxParentServers =
		3;

	/// <summary>
	/// Ask a server for the serial of a zone that it should serve.
	/// </summary>
	/// <param name="run">Runs the tool.</param>
	/// <param name="server">The server.</param>
	/// <param name="zone">The zone name.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The serial, or <c>None</c> if the server answered but does not serve the zone, or a failure if it did not
	/// answer.
	/// </returns>
	public static Task<Result<Maybe<uint>>> SerialAsync(
		RunTool run,
		IPEndPoint server,
		DomainName zone,
		CancellationToken ct) =>
		AskAsync(
			run,
			["@" + server.Address, "-p", server.Port.ToString(CultureInfo.InvariantCulture), "+norecurse"],
			zone.Value,
			"SOA",
			ct)
			.MapAsync(answer => Serial(answer, zone.Value));

	/// <summary>
	/// Ask the parent of a zone which nameservers it lists for it, which are the ones set at the registrar.
	/// </summary>
	/// <remarks>
	/// Only the parent's own servers are asked. A resolver can return the zone's own NS records instead, which would
	/// match even when the registrar is out of date.
	/// </remarks>
	/// <param name="run">Runs the tool.</param>
	/// <param name="zone">The zone name.</param>
	/// <param name="ct">Cancellation token.</param>
	/// <returns>
	/// The nameservers, or none if the parent does not list the zone, or a failure if no parent server could say.
	/// </returns>
	public static Task<Result<ImmutableArray<DomainName>>> DelegationAsync(
		RunTool run,
		DomainName zone,
		CancellationToken ct) =>
		ParentAsync(run, zone, ct).BindAsync(x => AskParentAsync(run, zone, x.Name, x.Servers, ct));

	/// <summary>
	/// Read what <c>dig</c> printed.
	/// </summary>
	/// <param name="output">The output, with its comments, answer and authority sections.</param>
	/// <returns>The answer, or <c>None</c> if no server gave one.</returns>
	internal static Maybe<DigAnswer> Read(string output)
	{
		Maybe<string> status = M.None;
		var authoritative = false;
		var section = "";
		var records = new List<(string Section, DigRecord Record)>();
		foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
		{
			if (line.StartsWith(";; ->>HEADER<<-", StringComparison.Ordinal))
			{
				status = Between(line, "status: ", ",");
			}
			else if (line.StartsWith(";; flags:", StringComparison.Ordinal))
			{
				authoritative = Between(line, ";; flags:", ";").Split(' ').Contains("aa");
			}
			else if (line.EndsWith(" SECTION:", StringComparison.Ordinal))
			{
				section = Between(line, ";; ", " SECTION:");
			}
			else if (!line.StartsWith(';') && line.Split((char[]?)null, 5, StringSplitOptions.RemoveEmptyEntries) is
				[var name, _, "IN", var type, var data])
			{
				records.Add((section, new(name, type, data)));
			}
		}

		return status.Map(x => new DigAnswer(x, authoritative, In("ANSWER"), In("AUTHORITY")));

		ImmutableArray<DigRecord> In(string name) =>
			[.. records.Where(x => x.Section == name).Select(x => x.Record)];
	}

	private static Task<Result<DigAnswer>> AskAsync(
		RunTool run,
		ImmutableArray<string> server,
		string name,
		string type,
		CancellationToken ct) =>
		run(
			"dig",
			[
				"-r", // ignore any .digrc, which could change the output
				.. server,
				"-q", name, "-t", type,
				"+time=2", "+tries=2", "+noall", "+comments", "+answer", "+authority",
			],
			ct)
			.BindAsync(output => Read(output.StdOut).ToResult(() => R
				.Fail("{Server} did not answer", server.IsEmpty ? "The resolver" : server[0].TrimStart('@'))
				.WithKind(FailureKind.Unavailable)));

	// a server that isn't authoritative has the answer from somewhere else, so it doesn't serve the zone
	private static Maybe<uint> Serial(DigAnswer answer, string zone) =>
		answer.Authoritative
			? answer.Answer
				.FirstOrNone(x => x.Type == "SOA" && IsFor(x, zone))
				.Bind(x => x.Data.Split(' ') is [_, _, var serial, ..]
					? M.Parse<uint>(serial, CultureInfo.InvariantCulture)
					: M.None)
			: M.None;

	// the closest name above the zone that has nameservers: com for example.com, but co.uk for example.co.uk
	private static async Task<Result<(string Name, ImmutableArray<DomainName> Servers)>> ParentAsync(
		RunTool run,
		DomainName zone,
		CancellationToken ct)
	{
		var name = zone.Value;
		while (name != DomainName.Root.Value)
		{
			name = name[(name.IndexOf('.') + 1)..] is { Length: > 0 } above ? above : DomainName.Root.Value;
			switch (await AskAsync(run, [], name, "NS", ct).BindAsync(x => Servers(x, name)))
			{
				case Failure failure:
					return failure;
				case Ok<ImmutableArray<DomainName>>(var servers) when !servers.IsEmpty:
					return (name, servers);
			}
		}

		return R.Fail("No parent of {Zone} was found", zone.Value).WithKind(FailureKind.Unavailable);
	}

	private static async Task<Result<ImmutableArray<DomainName>>> AskParentAsync(
		RunTool run,
		DomainName zone,
		string parent,
		ImmutableArray<DomainName> servers,
		CancellationToken ct)
	{
		var last = R.Fail("{Parent} has no nameservers", parent).WithKind(FailureKind.Unavailable);
		foreach (var server in servers.Take(MaxParentServers))
		{
			var listed = await AskAsync(run, ["@" + server, "+norecurse"], zone.Value, "NS", ct)
				.BindAsync(answer => Listed(answer, zone.Value, parent, server));
			if (listed is not Failure failure)
			{
				return listed;
			}

			last = failure;
		}

		return last;
	}

	private static Result<ImmutableArray<DomainName>> Servers(DigAnswer answer, string name) =>
		answer.Status is "NOERROR" or "NXDOMAIN"
			? Hosts(answer.Answer, name)
			: R.Fail("The resolver could not look up {Name}: {Status}", name, answer.Status)
				.WithKind(FailureKind.Unavailable);

	private static Result<ImmutableArray<DomainName>> Listed(
		DigAnswer answer,
		string zone,
		string parent,
		DomainName server)
	{
		// with records in the answer section, the server is giving the zone's own, not the parent's
		if (answer.Answer.IsEmpty && answer.Status is "NOERROR" or "NXDOMAIN")
		{
			if (answer.Authority.Any(x => x.Type == "NS" && IsFor(x, zone)))
			{
				return Hosts(answer.Authority, zone);
			}

			if (answer.Authoritative && answer.Authority.Any(x => x.Type == "SOA" && IsFor(x, parent)))
			{
				return ImmutableArray<DomainName>.Empty;
			}
		}

		return R.Fail("{Server} did not say which nameservers {Parent} lists ({Status})", server, parent, answer.Status)
			.WithKind(FailureKind.Unavailable);
	}

	private static Result<ImmutableArray<DomainName>> Hosts(ImmutableArray<DigRecord> records, string name) =>
		records
			.Where(x => x.Type == "NS" && IsFor(x, name))
			.Select(x => DomainName.Parse(x.Data))
			.Collect()
			.Map(x => x.ToImmutableArray());

	private static bool IsFor(DigRecord record, string name) =>
		record.Name.Equals(name, StringComparison.OrdinalIgnoreCase);

	private static string Between(string line, string start, string end)
	{
		var from = line.IndexOf(start, StringComparison.Ordinal) + start.Length;
		var to = line.IndexOf(end, from, StringComparison.Ordinal);
		return line[from..(to < 0 ? line.Length : to)].Trim();
	}
}

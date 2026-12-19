// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Bind.Tests;

/// <summary>
/// Reading the answers of <c>dig</c> that real BIND in a container can't give: from a resolver, from several servers
/// and from ones that fail. The output is copied from dig 9.20, with other names.
/// </summary>
public class DigTests
{
	private const string NoAnswer =
		";; communications error to 192.0.2.1#53: timed out\n;; no servers could be reached\n";

	private static readonly string ComServers =
		Answer("NOERROR", "qr rd ra", "ANSWER", "com. 46986 IN NS a.gtld.example.", "com. 46986 IN NS b.gtld.example.");

	private static readonly string Referral =
		Answer(
			"NOERROR",
			"qr",
			"AUTHORITY",
			"example.com.\t\t172800\tIN\tNS\tNS1.first-ns.de.",
			"example.com.\t\t172800\tIN\tNS\tns0.1984.is.");

	private static CancellationToken Ct =>
		TestContext.Current.CancellationToken;

	[Fact]
	public async Task The_Parents_Own_Server_Is_Asked()
	{
		// Arrange
		var asked = new List<string>();

		// Act
		var result = await DelegationAsync("example.com", asked, ("com.", ComServers), ("@a.gtld.example.", Referral));

		// Assert
		Assert.Equal([Name("ns1.first-ns.de"), Name("ns0.1984.is")], result.AssertOk());
		Assert.Equal(["com.", "@a.gtld.example."], asked);
	}

	[Fact]
	public async Task The_Next_Server_Is_Asked_If_One_Does_Not_Say()
	{
		// Act
		var result = await DelegationAsync(
			"example.com", [], ("com.", ComServers), ("@a.gtld.example.", NoAnswer), ("@b.gtld.example.", Referral));

		// Assert
		Assert.Equal(2, result.AssertOk().Length);
	}

	// uk and not co.uk here, as a name with no servers of its own is part of the zone above it
	[Fact]
	public async Task The_Parent_Is_The_Closest_Name_With_Nameservers()
	{
		// Arrange
		const string Soa = "uk. 900 IN SOA ns.example. x.example. 1 2 3 4 5";
		var asked = new List<string>();

		// Act
		var result = await DelegationAsync(
			"example.co.uk",
			asked,
			("co.uk.", Answer("NOERROR", "qr rd ra", "AUTHORITY", Soa)),
			("uk.", Answer("NOERROR", "qr rd ra", "ANSWER", "uk. 900 IN NS ns.nic.example.")),
			("@ns.nic.example.", Answer("NXDOMAIN", "qr aa", "AUTHORITY", Soa)));

		// Assert
		Assert.Empty(result.AssertOk());
		Assert.Equal(["co.uk.", "uk.", "@ns.nic.example."], asked);
	}

	public static TheoryData<string, string> NotSaid => new()
	{
		{ NoAnswer, ComServers },
		{ Answer("SERVFAIL", "qr rd ra", "ANSWER"), ComServers },
		{ ComServers, NoAnswer },
		{ ComServers, Answer("REFUSED", "qr", "ANSWER") },
		{ ComServers, Answer("NXDOMAIN", "qr rd ra", "AUTHORITY", "com. 900 IN SOA a.example. x.example. 1 2 3 4 5") },
		// the zone's own records, not the parent's
		{ ComServers, Answer("NOERROR", "qr aa", "ANSWER", "example.com. 900 IN NS ns1.first-ns.de.") },
		{ ComServers, Answer("NOERROR", "qr", "AUTHORITY", ". 900 IN NS a.root.example.") },
		{ ComServers, Answer("NOERROR", "qr", "AUTHORITY", "example.com. 900 IN NS not\\032valid.example.") },
	};

	// each of these must be a failure, and not look like a registrar that lists nothing
	[Theory]
	[MemberData(nameof(NotSaid))]
	public async Task A_Lookup_That_Does_Not_Say_Is_A_Failure(string resolver, string server)
	{
		// Act
		var result = await DelegationAsync(
			"example.com", [], ("com.", resolver), ("@a.gtld.example.", server), ("@b.gtld.example.", server));

		// Assert
		result.AssertFailure();
	}

	[Fact]
	public async Task A_Serial_Is_Read_Only_From_A_Server_Responsible_For_The_Zone()
	{
		// Arrange
		const string Soa = "example.com. 3600 IN SOA ns1.first-ns.de. hostmaster.example.com. 2026121901 1 2 3 4";

		// Act
		var served = await SerialAsync(Answer("NOERROR", "qr aa", "ANSWER", Soa));
		var passedOn = await SerialAsync(Answer("NOERROR", "qr rd ra", "ANSWER", Soa));
		var refused = await SerialAsync(Answer("REFUSED", "qr", "ANSWER"));
		var retried = await SerialAsync(";; communications error to 192.0.2.1#53: timed out\n"
			+ Answer("NOERROR", "qr aa", "ANSWER", Soa));
		var noAnswer = await SerialAsync(NoAnswer);

		// Assert
		Assert.Equal(2026121901u, served.AssertOk().AssertSome());
		passedOn.AssertOk().AssertNone();
		refused.AssertOk().AssertNone();
		Assert.Equal(2026121901u, retried.AssertOk().AssertSome());
		noAnswer.AssertFailure();
	}

	private static string Answer(string status, string flags, string section, params string[] records) =>
		$"""
		;; Got answer:
		;; ->>HEADER<<- opcode: QUERY, status: {status}, id: 27810
		;; flags: {flags}; QUERY: 1, ANSWER: 0, AUTHORITY: 2, ADDITIONAL: 13

		;; OPT PSEUDOSECTION:
		; EDNS: version: 0, flags:; udp: 4096
		;; {section} SECTION:
		{string.Join('\n', records)}

		""";

	private static Task<Result<Maybe<uint>>> SerialAsync(string output) =>
		Dig.SerialAsync(
			(_, _, _) => Output(output), new(IPAddress.Parse("192.0.2.1"), Dig.Port), ExampleCom, Ct);

	// each answer is for a server, or for a name that the resolver is asked about
	private static Task<Result<System.Collections.Immutable.ImmutableArray<Domain.DomainName>>> DelegationAsync(
		string zone,
		List<string> asked,
		params (string Question, string Output)[] answers) =>
		Dig.DelegationAsync(
			(_, args, _) =>
			{
				var question = args.FirstOrDefault(x => x.StartsWith('@')) ?? args[args.ToList().IndexOf("-q") + 1];
				asked.Add(question);
				return Output(answers.Single(x => x.Question == question).Output);
			},
			Name(zone),
			Ct);

	private static Task<Result<ProcessOutput>> Output(string text) =>
		R.Wrap(new ProcessOutput(0, text, "")).AsTask();
}

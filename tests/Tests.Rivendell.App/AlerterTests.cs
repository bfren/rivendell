// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using System.Net;
using Rivendell.Domain;
using static Rivendell.App.Tests.PublishFixture;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.App.Tests;

public class AlerterTests
{
	private const string OutOfDate =
		"example.com: Hetzner 192.0.2.53 is still out of date after 4 hours.";

	private const string UpToDate =
		"example.com: Hetzner 192.0.2.53 is up to date.";

	private const string NotTold =
		"example.com: BIND still hasn't been told about a change after 10 minutes.";

	private const string NotLoaded =
		"example.com: BIND still hasn't loaded the latest zone file after 10 minutes. Its log says why.";

	private const string Silent =
		"Hetzner 192.0.2.53 still hasn't answered after 4 hours.";

	private const string Answering =
		"Hetzner 192.0.2.53 is answering again.";

	private const string OtherSilent =
		"Hetzner 192.0.2.54 still hasn't answered after 4 hours.";

	private const string HomeOffline =
		"None of the providers' nameservers has answered for 4 hours. Home may be offline.";

	private const string HomeOnline =
		"A provider's nameserver is answering again, so home is online.";

	private static readonly IPAddress Address =
		IPAddress.Parse("192.0.2.53");

	private static readonly IPAddress Other =
		IPAddress.Parse("192.0.2.54");

	private static readonly Zone Example =
		With() with { Providers = [Use(Hetzner with { NsAddresses = [Address, Other] })] };

	private static readonly Result<Maybe<uint>> NoAnswer =
		R.Fail("no answer");

	private static readonly Result<Maybe<uint>> NotServed =
		R.Wrap<Maybe<uint>>(M.None);

	// what was sent about zones. What was sent about nameservers that don't answer is kept apart in answers, so that
	// the tests of the one can't be passed or failed by the other (#173)
	private readonly List<string> sent =
		[];

	private readonly List<string> answers =
		[];

	// every message as it was sent
	private readonly List<string> messages =
		[];

	private readonly Func<long, Maybe<Observation>> seenByAll;

	private Func<long, Maybe<Observation>> seen;

	private Func<Result<Maybe<DateTimeOffset>>> newestBackup;

	private DateTimeOffset now =
		Now;

	private Result<ImmutableArray<Zone>> zones =
		R.Wrap<ImmutableArray<Zone>>([Example]);

	private Result<ImmutableArray<DomainName>> pending =
		R.Wrap(ImmutableArray<DomainName>.Empty);

	private Result<Maybe<uint>> loaded =
		Serial(Example.Serial);

	private Result<Maybe<uint>> theirs =
		Serial(Example.Serial);

	private Result<Maybe<uint>> others =
		Serial(Example.Serial);

	private Result<bool> accepted =
		R.True;

	private Alerter alerter;

	public AlerterTests()
	{
		seenByAll = _ => Seen(theirs, others);
		seen = seenByAll;
		newestBackup = () => R.Wrap(M.Wrap(now)); // so that only its own tests send about it
		alerter = Start();
	}

	private Alerter Start() =>
		new(new(
			Zones: _ => zones.AsTask(),
			Pending: _ => pending.AsTask(),
			Loaded: (_, _) => loaded.AsTask(),
			Seen: id => seen(id),
			NewestBackup: () => newestBackup(),
			Send: (text, _) =>
			{
				messages.Add(text);
				var lines = text.Split('\n').ToLookup(x => x.Contains("answer", StringComparison.Ordinal));
				answers.AddRange(lines[true]);
				if (lines[false].Any())
				{
					sent.Add(string.Join('\n', lines[false]));
				}

				return accepted.AsTask();
			},
			Now: () => now,
			BindLimit: Alerter.DefaultBindLimit));

	private Observation Seen(Result<Maybe<uint>> address, Result<Maybe<uint>> other) =>
		new(
			Example.Serial,
			Serial(Example.Serial),
			ImmutableDictionary<IPAddress, Result<Maybe<uint>>>.Empty.Add(Address, address).Add(Other, other),
			R.Fail("not asked"),
			now);

	[Fact]
	public async Task Nothing_Is_Sent_When_Nothing_Is_Wrong()
	{
		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromDays(1));

		// Assert
		Assert.Empty(sent);
	}

	[Fact]
	public async Task A_Provider_That_Stays_Out_Of_Date_Is_Sent_Once_And_So_Is_Its_Recovery()
	{
		// Arrange
		theirs = Serial(Example.Serial - 1);

		// Act and assert
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromMinutes(239));
		Assert.Empty(sent);

		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromDays(1));
		Assert.Equal([OutOfDate], sent);

		theirs = Serial(Example.Serial);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		Assert.Equal([OutOfDate, UpToDate], sent);
	}

	[Fact]
	public async Task A_Provider_That_Does_Not_Serve_The_Zone_Is_Sent()
	{
		// Arrange
		theirs = NotServed;

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.ProviderLimit);

		// Assert
		Assert.Equal(["example.com: Hetzner 192.0.2.53 still doesn't serve this zone after 4 hours."], sent);
	}

	// each change is out of date at the providers for a moment, and many of them must not add up to an alert
	[Fact]
	public async Task The_Time_Starts_Again_After_Being_Up_To_Date()
	{
		// Act
		foreach (var _ in Enumerable.Range(0, 3))
		{
			theirs = Serial(Example.Serial - 1);
			await CheckAfterAsync(TimeSpan.FromHours(3));
			theirs = Serial(Example.Serial);
			await CheckAfterAsync(TimeSpan.FromHours(3));
		}

		// Assert
		Assert.Empty(sent);
	}

	// with one time for the whole provider, the one that never answers would hide that the other was up to date between
	[Fact]
	public async Task A_Nameserver_That_Never_Answers_Does_Not_Join_Short_Delays_At_Another()
	{
		// Arrange
		others = NoAnswer;

		// Act
		foreach (var _ in Enumerable.Range(0, 3))
		{
			theirs = Serial(Example.Serial - 1);
			await CheckAfterAsync(TimeSpan.FromHours(3));
			theirs = Serial(Example.Serial);
			await CheckAfterAsync(TimeSpan.FromHours(3));
		}

		// Assert
		Assert.Empty(sent);
	}

	[Fact]
	public async Task A_Nameserver_That_Is_Out_Of_Date_And_Sometimes_Silent_Is_Sent_Even_If_Another_Is_Up_To_Date()
	{
		// Act
		foreach (var answer in new[] { Serial(Example.Serial - 1), NoAnswer, Serial(Example.Serial - 1) })
		{
			theirs = answer;
			await CheckAfterAsync(TimeSpan.FromHours(2));
		}

		// Assert
		Assert.Equal([OutOfDate], sent);
	}

	// no answer says nothing about what the provider serves
	[Fact]
	public async Task No_Answer_Neither_Starts_Nor_Ends_Anything()
	{
		// Act and assert
		theirs = NoAnswer;
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromDays(1));
		theirs = Serial(Example.Serial - 1);
		await CheckAfterAsync(TimeSpan.Zero);
		Assert.Empty(sent);

		theirs = NoAnswer;
		await CheckAfterAsync(Alerter.ProviderLimit);
		Assert.Empty(sent);

		theirs = Serial(Example.Serial - 1);
		await CheckAfterAsync(TimeSpan.Zero);
		theirs = NoAnswer;
		await CheckAfterAsync(TimeSpan.FromDays(1));
		Assert.Equal([OutOfDate], sent);
	}

	[Fact]
	public async Task An_Alert_That_Is_Not_Accepted_Is_Sent_Again()
	{
		// Arrange
		theirs = Serial(Example.Serial - 1);
		accepted = R.Fail("ntfy is down");
		await CheckAfterAsync(TimeSpan.Zero);
		now += Alerter.ProviderLimit;

		// Act and assert
		(await alerter.CheckAsync(Ct)).AssertFailure();
		accepted = R.True;
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		Assert.Equal([OutOfDate, OutOfDate], sent);

		theirs = Serial(Example.Serial);
		accepted = R.Fail("ntfy is down");
		(await alerter.CheckAsync(Ct)).AssertFailure();
		accepted = R.True;
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		Assert.Equal([OutOfDate, OutOfDate, UpToDate, UpToDate], sent);
	}

	// BIND can't have loaded a change that it hasn't been told about, so that is not sent as well
	[Fact]
	public async Task A_Change_That_Bind_Has_Not_Been_Told_About_Is_Sent()
	{
		// Arrange
		pending = R.Wrap<ImmutableArray<DomainName>>([Example.Name]);
		loaded = Serial(Example.Serial - 1);

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromMinutes(9));
		Assert.Empty(sent);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		pending = R.Wrap(ImmutableArray<DomainName>.Empty);
		loaded = Serial(Example.Serial);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));

		// Assert
		Assert.Equal([NotTold, "example.com: BIND has been told about the change."], sent);
	}

	// BIND would go on serving it
	[Fact]
	public async Task A_Removed_Zone_That_Bind_Has_Not_Been_Told_About_Is_Sent()
	{
		// Arrange
		zones = R.Wrap(ImmutableArray<Zone>.Empty);
		pending = R.Wrap<ImmutableArray<DomainName>>([Example.Name]);

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromMinutes(10));
		pending = R.Wrap(ImmutableArray<DomainName>.Empty);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromMinutes(1));

		// Assert
		Assert.Equal([NotTold, "example.com: BIND has been told about the change."], sent);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)] // BIND couldn't load the zone at all
	public async Task A_File_That_Bind_Has_Not_Loaded_Is_Sent(bool hasOldFile)
	{
		// Arrange
		loaded = hasOldFile ? Serial(Example.Serial - 1) : NotServed;

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromMinutes(10));
		loaded = NoAnswer;
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		loaded = Serial(Example.Serial);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));

		// Assert
		Assert.Equal([NotLoaded, "example.com: BIND has loaded the latest zone file."], sent);
	}

	[Fact]
	public async Task A_Zone_That_Is_Removed_Is_Forgotten()
	{
		// Arrange
		theirs = Serial(Example.Serial - 1);
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.ProviderLimit);

		// Act
		zones = R.Wrap(ImmutableArray<Zone>.Empty);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		zones = R.Wrap<ImmutableArray<Zone>>([Example]);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));

		// Assert
		Assert.Equal([OutOfDate], sent);
	}

	[Fact]
	public async Task Not_Being_Able_To_Load_The_Zones_Forgets_Nothing()
	{
		// Arrange
		theirs = Serial(Example.Serial - 1);
		await CheckAfterAsync(TimeSpan.Zero);

		// Act
		zones = R.Fail("the database is locked");
		(await alerter.CheckAsync(Ct)).AssertFailure();
		zones = R.Wrap<ImmutableArray<Zone>>([Example]);
		await CheckAfterAsync(Alerter.ProviderLimit);

		// Assert
		Assert.Equal([OutOfDate], sent);
	}

	// a provider that fails can affect every zone. ntfy refuses a long message, which would then be sent for ever
	[Fact]
	public async Task Everything_Is_Sent_In_One_Message_That_Is_Not_Too_Long()
	{
		// Arrange
		zones = R.Wrap(Enumerable.Range(1, 40)
			.Select(x => Example with { Id = x, Name = Name($"{new string('a', 60)}.{new string('b', 60)}.zone{x}.example") })
			.ToImmutableArray());
		theirs = Serial(Example.Serial - 1);

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.ProviderLimit);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));

		// Assert
		var text = Assert.Single(sent);
		Assert.InRange(text.Length, 1, 4096);
		Assert.Equal(13, text.Split('\n').Length);
		Assert.EndsWith("\nAnd 28 more.", text);
	}

	[Fact]
	public async Task The_Checks_Go_On_After_A_Failure_Or_An_Exception()
	{
		// Arrange
		var loads = 0;
		var log = new List<string>();
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
		var broken = new Alerter(new(
			Zones: async _ =>
			{
				switch (++loads)
				{
					case 1:
						return R.Fail("it is broken");
					case 2:
						throw new InvalidOperationException("it is very broken");
					default:
						await stop.CancelAsync();
						return R.Fail("it was stopped"); // so not logged
				}
			},
			Pending: _ => pending.AsTask(),
			Loaded: (_, _) => loaded.AsTask(),
			Seen: _ => M.None,
			Send: (_, _) => R.True.AsTask(),
			Now: () => now,
			NewestBackup: () => R.Wrap(M.Wrap(Now)),
			BindLimit: TimeSpan.Zero));

		// Act
		await broken.RunAsync(TimeSpan.FromMilliseconds(1), f => log.Add(f.ToString()), stop.Token)
			.WaitAsync(TimeSpan.FromSeconds(30), Ct);

		// Assert
		Assert.Equal(3, loads);
		Assert.Equal(2, log.Count);
	}

	[Fact]
	public async Task A_Nameserver_That_Does_Not_Answer_Is_Sent_Once_And_So_Is_Its_Answering_Again()
	{
		// Arrange
		theirs = NoAnswer;

		// Act and assert
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromMinutes(239));
		Assert.Empty(answers);

		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromDays(1));
		Assert.Equal([Silent], answers);

		theirs = Serial(Example.Serial - 1); // any answer will do, even an old serial
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		Assert.Equal([Silent, Answering], answers);
		Assert.Empty(sent);
	}

	[Fact]
	public async Task A_Nameserver_That_Answers_Without_The_Zone_Is_Answering()
	{
		// Arrange
		theirs = NotServed;

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromDays(1));

		// Assert
		Assert.Empty(answers);
	}

	[Fact]
	public async Task The_Time_Of_A_Nameserver_Starts_Again_After_An_Answer()
	{
		// Act
		foreach (var _ in Enumerable.Range(0, 3))
		{
			theirs = NoAnswer;
			await CheckAfterAsync(TimeSpan.FromHours(3));
			theirs = Serial(Example.Serial);
			await CheckAfterAsync(TimeSpan.FromHours(3));
		}

		// Assert
		Assert.Empty(answers);
	}

	// the mark is unknown in each of these, but the nameserver answered or was never asked
	[Theory]
	[InlineData("not checked")]
	[InlineData("changed since the check")]
	[InlineData("home's serial not read")]
	[InlineData("not asked")]
	public async Task An_Unknown_Mark_With_Another_Cause_Is_Not_A_Nameserver_That_Does_Not_Answer(string cause)
	{
		// Arrange
		var answered = Seen(Serial(Example.Serial), Serial(Example.Serial));
		seen = _ => cause switch
		{
			"not checked" => M.None,
			"changed since the check" => answered with { Serial = Example.Serial - 1 },
			"home's serial not read" => answered with { Home = R.Fail("no answer") },
			_ => answered with { Nameservers = answered.Nameservers.Remove(Address) },
		};

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromDays(1));

		// Assert
		Assert.Empty(messages);
	}

	[Fact]
	public async Task A_Nameserver_That_Does_Not_Answer_Is_Sent_Whatever_Its_Mark_Would_Be()
	{
		// Arrange
		seen = _ => Seen(NoAnswer, Serial(Example.Serial)) with { Serial = Example.Serial - 1, Home = NoAnswer };

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.SilentLimit);

		// Assert
		Assert.Equal([Silent], messages);
	}

	[Fact]
	public async Task A_Nameserver_That_Fails_One_Zone_But_Answers_Another_Is_Answering()
	{
		// Arrange
		zones = R.Wrap<ImmutableArray<Zone>>([Example, Example with { Id = 2, Name = Name("example.net") }]);
		seen = id => Seen(id == 2 ? NoAnswer : Serial(Example.Serial), Serial(Example.Serial));

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromDays(1));

		// Assert
		Assert.Empty(messages);
	}

	[Fact]
	public async Task A_Nameserver_That_Fails_Every_Zone_Is_Sent_Once_And_Not_For_Each_Zone()
	{
		// Arrange
		zones = R.Wrap(Enumerable.Range(1, 3)
			.Select(x => Example with { Id = x, Name = Name($"zone{x}.example") })
			.ToImmutableArray());
		theirs = NoAnswer;

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.SilentLimit);
		theirs = Serial(Example.Serial);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));

		// Assert
		Assert.Equal([Silent, Answering], messages);
	}

	// nothing is known until the first check, so the time starts then and not when the app did
	[Fact]
	public async Task The_Time_Starts_When_A_Nameserver_Is_First_Seen_Not_To_Answer()
	{
		// Arrange
		theirs = NoAnswer;
		seen = _ => M.None;
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromHours(5));

		// Act and assert
		seen = seenByAll;
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromMinutes(239));
		Assert.Empty(answers);

		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		Assert.Equal([Silent], answers);
	}

	// what the alerter holds is not saved, as for the other alerts: the time starts again, and an alert can be repeated
	[Fact]
	public async Task A_Restart_Starts_The_Time_Again()
	{
		// Arrange
		theirs = NoAnswer;
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromHours(3));

		// Act and assert
		alerter = Start();
		await CheckAfterAsync(TimeSpan.FromHours(3));
		Assert.Empty(answers);

		await CheckAfterAsync(TimeSpan.FromHours(4));
		Assert.Equal([Silent], answers);

		alerter = Start();
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.SilentLimit);
		Assert.Equal([Silent, Silent], answers);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task A_Nameserver_That_Is_No_Longer_Used_Is_Forgotten(bool alerted, bool wholeProvider)
	{
		// Arrange
		ImmutableArray<Zone> without =
		[
			Example with
			{
				Providers = [Use((wholeProvider ? FreeDns : Hetzner) with { NsAddresses = [Other] })],
			},
		];
		theirs = NoAnswer;
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(alerted ? Alerter.SilentLimit : TimeSpan.FromHours(3));
		var before = answers.ToArray();

		// Act and assert
		zones = R.Wrap(without);
		await CheckAfterAsync(TimeSpan.FromHours(3));
		await CheckAfterAsync(TimeSpan.FromDays(1));
		Assert.Equal(alerted ? [Silent] : [], before);
		Assert.Equal(before, answers);

		// used again, it is new
		zones = R.Wrap<ImmutableArray<Zone>>([Example]);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromMinutes(239));
		Assert.Equal(before, answers);

		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		Assert.Equal([.. before, Silent], answers);
	}

	[Fact]
	public async Task When_No_Nameserver_Answers_One_Alert_Says_Home_May_Be_Offline_And_One_That_It_Is_Not()
	{
		// Arrange
		theirs = NoAnswer;
		others = NoAnswer;

		// Act and assert
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromMinutes(239));
		Assert.Empty(messages);

		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromDays(1));
		Assert.Equal([HomeOffline], messages);

		theirs = Serial(Example.Serial);
		others = Serial(Example.Serial);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromDays(1));
		Assert.Equal([HomeOffline, HomeOnline], messages);
	}

	// the ones that are still silent were not known to be silent on their own until now
	[Theory]
	[InlineData(3)] // before the alert about home
	[InlineData(5)] // after it
	public async Task When_Some_Answer_Again_The_Rest_Start_Their_Own_Time_Then(int hours)
	{
		// Arrange
		theirs = NoAnswer;
		others = NoAnswer;
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromHours(hours));
		string[] about = hours < 4 ? [] : [HomeOffline, HomeOnline];

		// Act and assert
		others = Serial(Example.Serial);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromMinutes(239));
		Assert.Equal(about, messages);

		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromDays(1));
		Assert.Equal([.. about, Silent], messages);
	}

	// while none answers, nothing says that this one would have gone on being silent
	[Fact]
	public async Task A_Time_That_Had_Started_Starts_Again_When_Others_Answer_After_None_Did()
	{
		// Arrange
		theirs = NoAnswer;
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromHours(3));
		others = NoAnswer;
		await CheckAfterAsync(TimeSpan.FromHours(2));

		// Act and assert
		others = Serial(Example.Serial);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromMinutes(239));
		Assert.Empty(messages);

		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		Assert.Equal([Silent], messages);
	}

	[Fact]
	public async Task A_Nameserver_Already_Sent_Is_Neither_Repeated_Nor_Ended_While_None_Answers()
	{
		// Arrange
		theirs = NoAnswer;
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.SilentLimit);

		// Act and assert
		others = NoAnswer;
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromMinutes(239));
		Assert.Equal([Silent], messages);

		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromDays(1));
		Assert.Equal([Silent, HomeOffline], messages);

		others = Serial(Example.Serial);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromDays(1));
		Assert.Equal([Silent, HomeOffline, HomeOnline], messages);

		theirs = Serial(Example.Serial);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromDays(1));
		Assert.Equal([Silent, HomeOffline, HomeOnline, Answering], messages);
	}

	[Fact]
	public async Task When_All_Answer_Again_Home_And_A_Nameserver_Already_Sent_Are_Ended_In_One_Message()
	{
		// Arrange
		theirs = NoAnswer;
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.SilentLimit);
		others = NoAnswer;
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(Alerter.SilentLimit);

		// Act
		theirs = Serial(Example.Serial);
		others = Serial(Example.Serial);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromDays(1));

		// Assert
		Assert.Equal([Silent, HomeOffline, $"{HomeOnline}\n{Answering}"], messages);
	}

	// nothing can tell the two causes apart, so there is one alert, and it is the one about home
	[Fact]
	public async Task With_Only_One_Nameserver_The_Alert_Is_The_One_About_Home()
	{
		// Arrange
		zones = R.Wrap<ImmutableArray<Zone>>(
			[Example with { Providers = [Use(Hetzner with { NsAddresses = [Address] })] }]);
		theirs = NoAnswer;

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.SilentLimit);
		await CheckAfterAsync(TimeSpan.FromDays(1));
		theirs = Serial(Example.Serial);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromDays(1));

		// Assert
		Assert.Equal([HomeOffline, HomeOnline], messages);
	}

	// a nameserver with no result yet is not one that answers, so it doesn't end the time
	[Fact]
	public async Task A_Nameserver_That_Has_Not_Been_Asked_Does_Not_Show_That_Home_Is_Online()
	{
		// Arrange
		var all = Seen(NoAnswer, NoAnswer);
		seen = _ => all with { Nameservers = all.Nameservers.Remove(Other) };

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.SilentLimit);

		// Assert
		Assert.Equal([HomeOffline], messages);
	}

	[Fact]
	public async Task With_No_Zones_Or_No_Nameservers_Nothing_Is_Sent_And_Home_Is_Forgotten()
	{
		// Arrange
		theirs = NoAnswer;
		others = NoAnswer;
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.SilentLimit);

		// Act and assert
		zones = R.Wrap(ImmutableArray<Zone>.Empty);
		await CheckAfterAsync(TimeSpan.FromDays(1));
		zones = R.Wrap<ImmutableArray<Zone>>([Example with { Providers = [Use(Hetzner)] }]);
		await CheckAfterAsync(TimeSpan.FromDays(1));
		Assert.Equal([HomeOffline], messages);

		// with nameservers again, it is new: no alert that home is online, and the time starts again
		theirs = Serial(Example.Serial);
		zones = R.Wrap<ImmutableArray<Zone>>([Example]);
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		Assert.Equal([HomeOffline], messages);
	}

	[Fact]
	public async Task An_Alert_About_A_Nameserver_That_Is_Not_Accepted_Is_Sent_Again()
	{
		// Arrange
		theirs = NoAnswer;
		accepted = R.Fail("ntfy is down");
		await CheckAfterAsync(TimeSpan.Zero);
		now += Alerter.SilentLimit;

		// Act
		(await alerter.CheckAsync(Ct)).AssertFailure();
		accepted = R.True;
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromMinutes(1));

		// Assert
		Assert.Equal([Silent, Silent], messages);
	}

	// a message can be cut short, and what is wrong everywhere matters more than what is wrong with one zone
	[Fact]
	public async Task Nameservers_That_Do_Not_Answer_Come_First_In_The_Message_With_The_Zones()
	{
		// Arrange
		theirs = Serial(Example.Serial - 1);
		others = NoAnswer;

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.SilentLimit);

		// Assert
		Assert.Equal([$"{OtherSilent}\n{OutOfDate}"], messages);
	}

	// the containers have no IPv6, so such an address never answers home, however well the nameserver works
	[Fact]
	public async Task An_IPv6_Address_That_Does_Not_Answer_Is_Not_Sent()
	{
		// Arrange
		var six = IPAddress.Parse("2001:db8::53");
		zones = R.Wrap<ImmutableArray<Zone>>(
			[Example with { Providers = [Use(Hetzner with { NsAddresses = [Address, six] })] }]);
		var all = Seen(Serial(Example.Serial), Serial(Example.Serial));
		seen = _ => all with { Nameservers = all.Nameservers.Add(six, NoAnswer) };

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(TimeSpan.FromDays(1));

		// Assert
		Assert.Empty(messages);
	}

	// they are not counted, so they are neither all the nameservers nor any of them
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task A_Provider_With_Only_IPv6_Addresses_Does_Not_Count_Towards_Home(bool alone)
	{
		// Arrange
		var six = IPAddress.Parse("2001:db8::53");
		var onlySix = Use(FreeDns with { NsAddresses = [six] });
		zones = R.Wrap<ImmutableArray<Zone>>(
			[Example with { Providers = alone ? [onlySix] : [.. Example.Providers, onlySix] }]);
		var all = Seen(Serial(Example.Serial), NoAnswer);
		seen = _ => all with { Nameservers = all.Nameservers.Add(six, NoAnswer) };

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.SilentLimit);
		await CheckAfterAsync(TimeSpan.FromDays(1));

		// Assert: alone, it is as if there were no nameservers. With others, one of them answers and one does not
		Assert.Equal(alone ? [] : [OtherSilent], messages);
	}

	private const string NoBackup =
		"Rivendell has seen no new backup of home for 36 hours. The Backups page may say why.";

	private const string BackedUp =
		"Home has been backed up.";

	// the time counts from the backup and not from the first look, so a restart doesn't put it off (#236)
	[Fact]
	public async Task An_Old_Backup_Is_Sent_Once_And_So_Is_A_New_One()
	{
		// Arrange
		var made = now;
		newestBackup = () => R.Wrap(M.Wrap(made));

		// Act
		await CheckAfterAsync(Alerter.BackupLimit - TimeSpan.FromMinutes(1));
		var early = messages.Count;
		alerter = Start();
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		made = now;
		await CheckAfterAsync(TimeSpan.FromMinutes(1));
		await CheckAfterAsync(TimeSpan.FromMinutes(1));

		// Assert
		Assert.Equal(0, early);
		Assert.Equal([NoBackup, BackedUp], messages);
	}

	// a new installation has none until 23:00, but if the first never comes, or the folder can't be read, nothing else
	// says so
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task With_No_Backups_The_Time_Counts_From_The_First_Look(bool readable)
	{
		// Arrange
		newestBackup = () => readable ? R.Wrap<Maybe<DateTimeOffset>>(M.None) : R.Fail("no permission");

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.BackupLimit - TimeSpan.FromMinutes(1));
		var early = messages.Count;
		await CheckAfterAsync(TimeSpan.FromMinutes(1));

		// Assert
		Assert.Equal(0, early);
		Assert.Equal([NoBackup], messages);
	}

	// one that isn't finished has another name, and must not count as a backup
	[Fact]
	public async Task The_Newest_Backup_Is_Found_By_When_It_Was_Made()
	{
		// Arrange
		using var fixture = await CreateAsync();
		var folder = fixture.Settings.BackupDirectory;
		var made = new DateTimeOffset(2026, 12, 25, 23, 0, 0, TimeSpan.Zero);
		foreach (var (name, time) in new[]
		{
			("2026-12-25-2300", made),
			("2026-12-24-2300", made.AddDays(-1)),
			(".2026-12-26-2300", made.AddDays(1)),
		})
		{
			Directory.CreateDirectory(Path.Combine(folder, name)).LastWriteTimeUtc = time.UtcDateTime;
		}

		var topic = new Bind.NtfyTopic(new("https://ntfy.invalid/topic"), "token");

		// Act
		var newest = Deps.ForAlerts(fixture.Settings, topic, new(Deps.ForCheck(fixture.Settings))).NewestBackup();

		// Assert
		Assert.Equal(made, newest.AssertOk().AssertSome());
	}

	// with nowhere to send alerts nothing looks, so nothing is counted either
	[Fact]
	public async Task Without_A_Topic_There_Is_No_Alerter()
	{
		// Arrange
		using var fixture = await CreateAsync();

		// Act
		var result = new Composition(fixture.Settings).Alerter;

		// Assert
		result.AssertNone();
	}

	private async Task CheckAfterAsync(TimeSpan time)
	{
		now += time;
		(await alerter.CheckAsync(Ct)).AssertOk();
	}

	private static Result<Maybe<uint>> Serial(uint serial) =>
		R.Wrap(M.Wrap(serial));
}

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
		"example.com: Hetzner is still out of date after 4 hours (192.0.2.53).";

	private const string UpToDate =
		"example.com: Hetzner is up to date (192.0.2.53).";

	private const string NotTold =
		"example.com: BIND still hasn't been told about a change after 10 minutes.";

	private const string NotLoaded =
		"example.com: BIND still hasn't loaded the latest zone file after 10 minutes. Its log says why.";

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

	private readonly List<string> sent =
		[];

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

	private readonly Alerter alerter;

	public AlerterTests() =>
		alerter = new(new(
			Zones: _ => zones.AsTask(),
			Pending: _ => pending.AsTask(),
			Loaded: (_, _) => loaded.AsTask(),
			Seen: id => new Observation(
				Example.Serial,
				Serial(Example.Serial),
				ImmutableDictionary<IPAddress, Result<Maybe<uint>>>.Empty.Add(Address, theirs).Add(Other, others),
				R.Fail("not asked"),
				now),
			Send: (text, _) =>
			{
				sent.Add(text);
				return accepted.AsTask();
			},
			Now: () => now,
			BindLimit: Alerter.DefaultBindLimit));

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
		Assert.Equal(["example.com: Hetzner still doesn't serve this zone after 4 hours (192.0.2.53)."], sent);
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

	[Fact]
	public async Task The_Nameservers_Of_A_Provider_Share_A_Line()
	{
		// Arrange
		theirs = others = Serial(Example.Serial - 1);

		// Act
		await CheckAfterAsync(TimeSpan.Zero);
		await CheckAfterAsync(Alerter.ProviderLimit);

		// Assert
		Assert.Equal(["example.com: Hetzner is still out of date after 4 hours (192.0.2.53, 192.0.2.54)."], sent);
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
			BindLimit: TimeSpan.Zero));

		// Act
		await broken.RunAsync(TimeSpan.FromMilliseconds(1), f => log.Add(f.ToString()), stop.Token)
			.WaitAsync(TimeSpan.FromSeconds(30), Ct);

		// Assert
		Assert.Equal(3, loads);
		Assert.Equal(2, log.Count);
	}

	private async Task CheckAfterAsync(TimeSpan time)
	{
		now += time;
		(await alerter.CheckAsync(Ct)).AssertOk();
	}

	private static Result<Maybe<uint>> Serial(uint serial) =>
		R.Wrap(M.Wrap(serial));
}

// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using static Rivendell.App.Tests.PublishFixture;

namespace Rivendell.App.Tests;

public class PublisherTests
{
	private static readonly TimeSpan Never =
		TimeSpan.FromDays(1);

	[Fact]
	public void Home_Ip_Updates_For_One_Zone_Are_Combined_Until_Another_Change()
	{
		// Arrange
		PublishRequest[] requests =
		[
			Update(1), Update(2), Update(1), // the third joins the first
			Update(1, PublishReason.Edit),
			Update(1), Update(1), // these come after the edit, so they join each other only
			Update(2, PublishReason.Edit),
			Update(2, PublishReason.Edit), // edits are never combined
		];

		// Act
		var result = Publisher.Combine(requests);

		// Assert
		Assert.Equal(["0,2", "1", "3", "4,5", "6", "7"], result.Select(x => string.Join(',', x.From)));
	}

	[Fact]
	public async Task Waiting_Home_Ip_Updates_Become_One_Publish_With_Every_Change()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var publisher = new Publisher(fixture.Deps);

		// Act: queued before it starts, so all three are waiting together
		var first = publisher.PublishAsync(SetAddress(zone, "192.0.2.2", PublishReason.Ddns));
		var second = publisher.PublishAsync(new EditZone(
			zone.Id,
			x => x with { Records = [x.Records[0] with { Ttl = 300 }] },
			PublishReason.Ddns));
		var edit = publisher.PublishAsync(new EditZone(zone.Id, x => x with { DefaultTtl = 300 }, PublishReason.Edit));
		await RunUntilAsync(publisher, Task.WhenAll(first, second, edit));

		// Assert
		Assert.Equal(zone.Serial + 1, (await first).AssertOk().Zones[0].Serial);
		Assert.Equal(zone.Serial + 1, (await second).AssertOk().Zones[0].Serial);
		Assert.Equal(zone.Serial + 2, (await edit).AssertOk().Zones[0].Serial);
		Assert.Contains("www 300 IN A 192.0.2.2\n", fixture.ZoneText());
		Assert.Equal(["edit", "ddns", "import"], (await fixture.HistoryAsync(zone.Id)).Select(x => x.Reason));
	}

	[Fact]
	public async Task A_Failed_Change_Is_Answered_And_The_Next_Still_Made()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var publisher = new Publisher(fixture.Deps);

		// Act
		var bad = publisher.PublishAsync(new RemoveZone(zone.Id + 1));
		var good = publisher.PublishAsync(SetAddress(zone, "192.0.2.2"));
		await RunUntilAsync(publisher, Task.WhenAll(bad, good));

		// Assert
		(await bad).AssertFailure().AssertKind(FailureKind.NotFound);
		(await good).AssertOk();
	}

	[Fact]
	public async Task A_Pending_Reload_Is_Logged_Then_Tried_Again()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var reloaded = new TaskCompletionSource();
		var tries = 0;
		fixture.Deps = fixture.Deps with
		{
			Reload = (_, _) =>
			{
				if (++tries < 3)
				{
					return R.Fail("it is broken").AsTask<bool>();
				}

				reloaded.TrySetResult();
				return R.True.AsTask();
			},
		};
		var publisher = new Publisher(fixture.Deps);

		// Act
		var published = publisher.PublishAsync(SetAddress(zone, "192.0.2.2"));
		var log = await RunUntilAsync(publisher, reloaded.Task, TimeSpan.FromMilliseconds(20));

		// Assert
		(await published).AssertOk().NotReloaded.AssertSome();
		Assert.Equal(["it is broken", "it is broken"], log);
	}

	[Fact]
	public async Task Stopping_Answers_Everyone_Waiting()
	{
		// Arrange
		using var fixture = await PublishFixture.CreateAsync();
		var zone = await fixture.AddAsync();
		var publisher = new Publisher(fixture.Deps);
		using var stop = new CancellationTokenSource();
		await stop.CancelAsync();

		// Act
		var before = publisher.PublishAsync(SetAddress(zone, "192.0.2.2"));
		await publisher.RunAsync(Never, _ => { }, stop.Token);
		var after = publisher.PublishAsync(SetAddress(zone, "192.0.2.2"));

		// Assert
		(await before.WaitAsync(Ct)).AssertFailure();
		(await after.WaitAsync(Ct)).AssertFailure().AssertKind(FailureKind.Unavailable);
		Assert.Equal(zone.Serial, (await fixture.LoadAsync(zone.Id)).Serial);
	}

	private static EditZone Update(long zoneId, string reason = PublishReason.Ddns) =>
		new(zoneId, x => x, reason);

	// run until a task ends, then stop cleanly
	private static async Task<List<string>> RunUntilAsync(Publisher publisher, Task done, TimeSpan? interval = null)
	{
		var log = new List<string>();
		using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
		var running = publisher.RunAsync(interval ?? Never, f => log.Add(f.ToString()), stop.Token);
		await Task.WhenAny(done, running).WaitAsync(TimeSpan.FromSeconds(30), Ct);
		await stop.CancelAsync();
		await running;
		return log;
	}
}

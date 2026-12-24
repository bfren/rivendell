// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Domain.Tests;

public class ZoneDiffTests
{
	[Fact]
	public void Compare_Gives_The_Lines_That_Differ_Without_The_Serial()
	{
		// Arrange
		var before = With(Rec(-1, "www", "A", "192.0.2.1"), Rec(-2, "mail", "A", "192.0.2.3"));
		var after = before with
		{
			Serial = before.Serial + 1,
			Soa = before.Soa with { Refresh = 7200 },
			Records = [Rec(-1, "www", "A", "192.0.2.2"), Rec(-2, "mail", "A", "192.0.2.3")],
		};

		// Act
		var changes = ZoneDiff.Compare(Version(before), Version(after));

		// Assert
		Assert.Equal(["3600 ; refresh", "www 3600 IN A 192.0.2.1"], changes.Removed);
		Assert.Equal(["7200 ; refresh", "www 3600 IN A 192.0.2.2"], changes.Added);
	}

	// a new key, or a version from before one was saved only for a real change (#136)
	[Fact]
	public void Compare_Gives_Nothing_When_Only_The_Serial_Differs()
	{
		// Arrange
		var before = With(Rec(-1, "www", "A", "192.0.2.1"));

		// Act
		var changes = ZoneDiff.Compare(Version(before), Version(before with { Serial = before.Serial + 1 }));

		// Assert
		Assert.Empty(changes.Removed);
		Assert.Empty(changes.Added);
	}

	// neither is in the zone file, so restoring a version can change only these (#136)
	[Fact]
	public void Compare_Shows_A_Change_To_A_Comment_Or_A_Ddns_Source()
	{
		// Arrange
		var before = With(Rec(-1, "www", "A", "192.0.2.1") with { Comment = "the old server" });
		var after = With(Rec(-1, "www", "A", "192.0.2.1") with { Ddns = "home", Comment = "the new server" });

		// Act
		var changes = ZoneDiff.Compare(Version(before), Version(after));

		// Assert
		Assert.Equal(["; www A 192.0.2.1 the old server"], changes.Removed);
		Assert.Equal(["; www A 192.0.2.1 [DDNS: home] the new server"], changes.Added);
	}

	private static (string Text, System.Collections.Immutable.ImmutableArray<Record> Records) Version(Zone zone) =>
		(ZoneFile.Render(zone), zone.Records);
}

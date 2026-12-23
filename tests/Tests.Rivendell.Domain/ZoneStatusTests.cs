// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Domain.Tests;

public class ZoneStatusTests
{
	// null: no answer; 0: an answer without the zone
	private static Result<Maybe<uint>> Found(int? serial) =>
		serial switch
		{
			null => R.Fail("no answer"),
			0 => R.Wrap<Maybe<uint>>(M.None),
			_ => R.Wrap(M.Wrap((uint)serial)),
		};

	[Theory]
	[InlineData(5, Mark.Same)]
	[InlineData(6, Mark.Same)] // signing raises the serial
	[InlineData(4, Mark.Different)]
	[InlineData(0, Mark.NotServed)]
	[InlineData(null, Mark.Unknown)]
	public void Home_Is_Compared_With_The_Saved_Serial(int? served, Mark expected) =>
		Assert.Equal(expected, ZoneStatus.Home(Found(served), 5));

	[Theory]
	[InlineData(5, 5, Mark.Same)]
	[InlineData(4, 5, Mark.Different)]
	[InlineData(6, 5, Mark.Different)] // ahead of home, such as after restoring a backup: it won't take new changes
	[InlineData(0, 5, Mark.NotServed)]
	[InlineData(0, null, Mark.NotServed)]
	[InlineData(null, 5, Mark.Unknown)]
	[InlineData(5, null, Mark.Unknown)]
	[InlineData(5, 0, Mark.Unknown)]
	public void A_Nameserver_Is_Compared_With_Home(int? found, int? home, Mark expected) =>
		Assert.Equal(expected, ZoneStatus.Nameserver(Found(found), Found(home)));

	[Theory]
	[InlineData(Mark.Same, Mark.Same, Mark.Same)]
	[InlineData(Mark.Same, Mark.Unknown, Mark.Unknown)]
	[InlineData(Mark.Unknown, Mark.Different, Mark.Different)]
	[InlineData(Mark.Different, Mark.NotServed, Mark.NotServed)]
	[InlineData(Mark.NotServed, Mark.Unknown, Mark.NotServed)]
	public void The_Worst_Server_Decides(Mark first, Mark second, Mark expected) =>
		Assert.Equal(expected, ZoneStatus.All([first, second]));

	[Fact]
	public void No_Servers_Are_Not_Up_To_Date() =>
		Assert.Equal(Mark.Unknown, ZoneStatus.All([]));

	[Fact]
	public void The_Order_And_Case_Of_Nameservers_Make_No_Difference()
	{
		// Act
		var (add, remove) = ZoneStatus.Registrar(
			With(), [Name("NS0.1984.is"), Name("robotns2.second-ns.de"), Name("ns1.first-ns.de")]);

		// Assert
		Assert.Empty(add);
		Assert.Empty(remove);
	}

	[Fact]
	public void Each_Nameserver_That_Differs_Is_To_Be_Added_Or_Removed()
	{
		// Act
		var (add, remove) = ZoneStatus.Registrar(
			With(), [Name("ns1.first-ns.de"), Name("robotns2.second-ns.de"), Name("ns.old.example")]);

		// Assert
		Assert.Equal([Name("ns0.1984.is")], add);
		Assert.Equal([Name("ns.old.example")], remove);
	}
}

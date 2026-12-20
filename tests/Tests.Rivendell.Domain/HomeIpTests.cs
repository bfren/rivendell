// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Net;
using static Rivendell.Domain.Tests.Zones;

namespace Rivendell.Domain.Tests;

public class HomeIpTests
{
	private static readonly IPAddress Address =
		IPAddress.Parse("8.8.4.4");

	[Fact]
	public void The_Address_Is_Read_From_The_Output_Of_Wg() =>
		Assert.Equal(Address, HomeIp.Read("lPSNQ1dZ1xnM6Ml0oTbXBvVnVh5VSyNG6EYIVwTVPVk=\t8.8.4.4:51820\n").AssertOk());

	[Theory]
	[InlineData("")]
	[InlineData("8.8.4.4")]
	[InlineData("8.8.4.4:51820")]
	[InlineData("key=\t(none)\n")] // home has not connected since the relay started
	[InlineData("key=\t[2606:4700::1111]:51820\n")]
	[InlineData("key=\t010.8.4.4:51820\n")]
	[InlineData("key=\t8.8.4.4:51820\nother=\t8.8.8.8:51820\n")]
	[InlineData("<html>Not found</html>")]
	public void Anything_But_One_IPv4_Address_Is_A_Failure(string endpoints) =>
		Assert.Contains("did not say", HomeIp.Read(endpoints).AssertFailure().ToString());

	[Theory]
	[InlineData("0.0.0.0")]
	[InlineData("10.18.7.2")]
	[InlineData("100.64.0.1")]
	[InlineData("127.0.0.1")]
	[InlineData("169.254.1.1")]
	[InlineData("172.17.0.1")] // what Docker would put in place of the real one
	[InlineData("172.31.255.255")]
	[InlineData("192.168.1.1")]
	[InlineData("203.0.113.7")]
	[InlineData("224.0.0.1")]
	[InlineData("255.255.255.255")]
	public void An_Address_That_Is_Not_Public_Is_A_Failure(string address) =>
		Assert.Contains("not a public address", HomeIp.Read($"key=\t{address}:51820\n").AssertFailure().ToString());

	[Theory]
	[InlineData("100.63.255.255")]
	[InlineData("100.128.0.0")]
	[InlineData("172.15.255.255")]
	[InlineData("172.32.0.0")]
	[InlineData("223.255.255.255")]
	public void An_Address_Just_Outside_Those_Ranges_Is_Public(string address) =>
		Assert.Equal(address, HomeIp.Read($"key=\t{address}:51820\n").AssertOk().ToString());

	[Fact]
	public void Only_A_Records_Marked_As_Ddns_Are_Updated()
	{
		// Arrange
		var zone = With(
			Rec(1, "www", "A", "192.0.2.1") with { Ddns = HomeIp.Source, Comment = "kept" },
			Rec(2, "www", "AAAA", "2001:db8::1") with { Ddns = HomeIp.Source },
			Rec(3, "fixed", "A", "192.0.2.1"));

		// Act
		var updated = HomeIp.Update(zone, Address);

		// Assert
		Assert.Equal([zone.Records[0] with { Data = new A(Address) }, .. zone.Records[1..]], updated.Records);
		Assert.True(HomeIp.IsOutOfDate(zone, Address));
		Assert.False(HomeIp.IsOutOfDate(updated, Address));
	}
}

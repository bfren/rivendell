// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Text.RegularExpressions;
using Rivendell.Domain;

namespace Rivendell.Web.Tests;

public class DeployTests
{
	// Otherwise a release that changed only Version would tell people to run the last one's images (#61).
	[Theory]
	[InlineData("primary/docker-compose.yml")]
	[InlineData("relay/docker-compose.yml")]
	[InlineData("setup/rv")]
	[InlineData("README.md")]
	public void The_Deploy_Files_Use_The_Images_Of_This_Version(string file)
	{
		// Arrange
		var version = Read("Version").Trim();

		// Act
		var images = Regex.Matches(Read($"deploy/{file}"), @"quay\.io/bfren/rivendell\S*").Select(x => x.Value);

		// Assert
		Assert.NotEmpty(images);
		Assert.All(images, x => Assert.EndsWith($":{version}", x, StringComparison.Ordinal));
	}

	// The relay would drop what a provider sends from an address that isn't let in (#69).
	[Theory]
	[InlineData(ProviderKind.Hetzner, "setup/setup.nu", @"hetzner: \[(.*)\]")]
	[InlineData(ProviderKind.Hetzner, "relay/.env.example", "SECONDARIES=(.*)")]
	[InlineData(ProviderKind.HurricaneElectric, "setup/setup.nu", @"hurricane: \[(.*)\]")]
	public void The_Relay_Lets_In_What_Each_Known_Provider_Uses(ProviderKind kind, string file, string pattern)
	{
		// Arrange
		var provider = KnownProviders.All.Single(x => x.Kind == kind);
		var used = provider.TransferIps.Concat(provider.NotifyIps).Select(x => x.ToString()).Distinct();

		// Act
		var list = Regex.Match(Read($"deploy/{file}"), pattern).Groups[1].Value;

		// Assert
		Assert.Equal(used.Order(), Regex.Matches(list, "[0-9.]+").Select(x => x.Value).Order());
	}

	private static string Read(string path) =>
		File.ReadAllText(Path.Combine(AppContext.BaseDirectory, path));
}

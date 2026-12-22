// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Text.RegularExpressions;

namespace Rivendell.Web.Tests;

public class DeployTests
{
	// Otherwise a release that changed only Version would tell people to run the last one's images (#61).
	[Theory]
	[InlineData("primary/docker-compose.yml")]
	[InlineData("relay/docker-compose.yml")]
	[InlineData("setup/rivendell")]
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

	private static string Read(string path) =>
		File.ReadAllText(Path.Combine(AppContext.BaseDirectory, path));
}

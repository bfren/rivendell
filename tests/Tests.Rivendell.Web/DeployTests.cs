// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Globalization;
using System.Text.RegularExpressions;
using Rivendell.Domain;

namespace Rivendell.Web.Tests;

public class DeployTests
{
	// Otherwise a release that changed only Version would tell people to run the last one's images (#61).
	[Theory]
	[InlineData("primary")]
	[InlineData("relay")]
	public void The_Settings_Have_This_Version(string machine)
	{
		// Arrange
		var version = Read("Version").Trim();

		// Act
		var settings = Read($"deploy/{machine}/.env.example").ReplaceLineEndings("\n").Split('\n');

		// Assert
		Assert.Contains($"RIVENDELL_VERSION={version}", settings);
	}

	[Fact]
	public void The_Steps_Use_This_Version()
	{
		// Arrange
		var version = Read("Version").Trim();

		// Act
		var versions = Regex.Matches(Read("deploy/README.md"), @"(quay\.io/bfren/rivendell[a-z-]*:|\./rv upgrade )(\d\S*)")
			.Select(x => x.Groups[2].Value);

		// Assert
		Assert.NotEmpty(versions);
		Assert.All(versions, x => Assert.Equal(version, x));
	}

	// An upgrade changes the versions only in .env, and Docker stops if a setting isn't there (#88).
	[Theory]
	[InlineData("primary")]
	[InlineData("relay")]
	public void The_Compose_Files_Take_Their_Versions_From_The_Settings(string machine)
	{
		// Arrange
		var compose = Read($"deploy/{machine}/docker-compose.yml");
		var settings = Regex.Matches(Read($"deploy/{machine}/.env.example"), "^([A-Z_]+)=", RegexOptions.Multiline)
			.Select(x => x.Groups[1].Value);

		// Act
		var images = Regex.Matches(compose, @"^\s*image: (.+)$", RegexOptions.Multiline).Select(x => x.Groups[1].Value);
		var used = Regex.Matches(compose, @"\$\{([A-Z_]+)").Select(x => x.Groups[1].Value);

		// Assert
		Assert.NotEmpty(images);
		Assert.All(images, x => Assert.Matches(@":\$\{[A-Z_]+_VERSION:\?", x));
		Assert.All(used, x => Assert.Contains(x, settings));
	}

	// The Backups page would say 28 days, whatever the setting is (#287).
	[Fact]
	public void The_App_Is_Told_How_Long_Backups_Are_Kept() =>
		Assert.Contains(
			"- Rivendell__BackupKeepFor=${BACKUP_KEEP_FOR:-28day}", Read("deploy/primary/docker-compose.yml"));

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

	// Docker makes an empty folder in place of a file that isn't there, and the container then fails to start (#74).
	[Theory]
	[InlineData("primary")]
	[InlineData("relay")]
	public void The_Files_That_Docker_Compose_Mounts_Exist(string machine)
	{
		// Arrange
		var compose = Read($"deploy/{machine}/docker-compose.yml");

		// Act
		var mounts = Regex.Matches(compose, @"^\s*- \./([^:\s]+):", RegexOptions.Multiline).Select(x => x.Groups[1].Value);

		// Assert
		Assert.NotEmpty(mounts);
		Assert.All(
			mounts.Where(x => !x.StartsWith("v/", StringComparison.Ordinal)), // setup or the containers make what is in v
			x => Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "deploy", machine, x)), x)
		);
	}

	// The app would find no log, and so never say why a provider was refused (#76). Its time must be the same everywhere.
	[Fact]
	public void BIND_Writes_The_Log_That_The_App_Reads()
	{
		// Arrange
		var folder = Regex.Match(Read("deploy/primary/docker-compose.yml"), @"\./v/bind:(\S+)").Groups[1].Value;

		// Act
		var conf = Read("deploy/primary/named.conf");

		// Assert
		Assert.Contains($"file \"{new BindPaths(folder).LogPath}\" versions 1 ", conf);
		Assert.Contains("print-time iso8601-utc;", conf);
	}

	// Forged queries that the relay lets through would use up a provider's allowance at BIND, so that its own checks
	// got no answer: at 10 a second, 18 forged ones stopped all 33 real ones (#151).
	[Fact]
	public void BIND_Answers_More_Than_The_Relay_Lets_Through()
	{
		// Arrange
		var conf = Read("deploy/primary/named.conf");
		var firewall = Read("deploy/relay/rivendell.nft");

		// Act
		var answers = Regex.Matches(conf, @"responses-per-second (\d+);").Select(Number);
		var let = Regex.Matches(firewall, @"limit rate over (\d+)/second").Select(Number);

		// Assert
		Assert.True(Assert.Single(answers) > Assert.Single(let));
	}

	private static int Number(Match match) =>
		int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);

	private static string Read(string path) =>
		File.ReadAllText(Path.Combine(AppContext.BaseDirectory, path));
}

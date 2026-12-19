// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using Rivendell.Domain;

namespace Rivendell.Bind.Tests;

/// <summary>
/// BIND running in a container that shares a temporary folder with the tests, with the versions of its tools that
/// the app image has. Without Docker, the tests are skipped, except in CI, where they fail.
/// </summary>
public sealed class BindContainer : IAsyncLifetime
{
	// the runtime image of the Dockerfile, so that Alpine and BIND are the same versions
	private const string Image =
		"quay.io/bfren/alpine-s6:alpine3.25-7.1";

	private const string NamedConf =
		"""
		include "/etc/bind/rndc.key";
		controls { inet 127.0.0.1 port 953 allow { 127.0.0.1; } keys { "rndc-key"; }; };
		options {
			directory "/";
			pid-file "/tmp/named.pid";
			session-keyfile "/tmp/session.key";
			listen-on port 5353 { 127.0.0.1; };
			listen-on-v6 { none; };
			recursion no;
			dnssec-validation no;
			notify no;
		};
		key "hetzner-xfr" { algorithm hmac-sha256; secret "c2VjcmV0c2VjcmV0"; };
		dnssec-policy "rivendell" { keys { csk lifetime unlimited algorithm ecdsap256sha256; }; };
		""";

	private readonly DirectoryInfo folder =
		Directory.CreateTempSubdirectory("rivendell-tests-");

	private string[] docker =
		[];

	private string id =
		"";

	/// <summary>
	/// Gets the paths of the shared folder, which are the same in the container.
	/// </summary>
	internal BindPaths Paths =>
		new(folder.FullName.Replace('\\', '/'));

	public async ValueTask InitializeAsync()
	{
		docker = await FindDockerAsync();
		if (docker.Length == 0)
		{
			return;
		}

		// the container sees the folder at /bind. A link gives it the same path as here, even a Windows path, which
		// is then relative to /, the working directory
		var setup =
			$"""
			set -e
			apk add --no-cache bind bind-tools
			chown root:root /etc/bind/rndc.key
			mkdir -p "$(dirname "/{Paths.Directory}")"
			ln -s /bind "/{Paths.Directory}"
			chmod 755 /bind
			cp /bind/named.conf /etc/bind/named.conf
			touch /bind/zones.conf
			named -g -c /etc/bind/named.conf > /tmp/named.log 2>&1 &
			for i in $(seq 50); do rndc status > /dev/null 2>&1 && exit 0; sleep 0.1; done
			cat /tmp/named.log
			exit 1
			""";
		var conf = NamedConf + $"\ninclude \"{Paths.ConfPath}\";\n";
		await File.WriteAllTextAsync(Path.Combine(folder.FullName, "named.conf"), conf);
		await File.WriteAllTextAsync(Path.Combine(folder.FullName, "setup.sh"), setup.ReplaceLineEndings("\n"));

		var mount = await MountPathAsync() + ":/bind";
		id = await DockerAsync(
			"run", "--detach", "--rm", "--workdir", "/", "--volume", mount, "--entrypoint", "sleep", Image, "600");
		await DockerAsync("exec", id, "sh", "/bind/setup.sh");
	}

	public async ValueTask DisposeAsync()
	{
		if (id.Length > 0)
		{
			await DockerAsync("rm", "--force", id);
		}

		folder.Delete(recursive: true);
	}

	/// <summary>
	/// Run a tool in the container, as the app runs it on its own machine.
	/// </summary>
	internal Task<Result<ProcessOutput>> RunAsync(string tool, IReadOnlyList<string> args, CancellationToken ct)
	{
		if (id.Length == 0)
		{
			Assert.SkipWhen(Environment.GetEnvironmentVariable("CI") is null, "Docker is not available.");
			Assert.Fail("Docker is not available, and CI must run these tests.");
		}

		return Proc.RunAsync(docker[0], [.. docker[1..], "exec", id, tool, .. args], ct);
	}

	/// <summary>
	/// Ask BIND for a record.
	/// </summary>
	internal async Task<string> DigAsync(string name, string type) =>
		(await RunAsync(
			"dig",
			["+short", "@127.0.0.1", "-p", "5353", name, type],
			TestContext.Current.CancellationToken)).AssertOk().StdOut.Trim();

	private static async Task<string[]> FindDockerAsync()
	{
		// not 'wsl --', which passes the arguments through a shell
		string[][] commands = [["docker"], ["wsl", "--exec", "docker"]];
		foreach (var command in commands)
		{
			var version = await Proc.RunAsync(command[0], [.. command[1..], "version"], CancellationToken.None);
			if (version is Ok<ProcessOutput>(var output) && output.ExitCode == 0)
			{
				return command;
			}
		}

		return [];
	}

	private async Task<string> MountPathAsync() =>
		docker[0] == "wsl"
			? await MustRunAsync("wsl", ["--exec", "wslpath", "-a", Paths.Directory])
			: Paths.Directory;

	private Task<string> DockerAsync(params string[] args) =>
		MustRunAsync(docker[0], [.. docker[1..], .. args]);

	private static async Task<string> MustRunAsync(string command, string[] args)
	{
		var output = (await Proc.RunAsync(command, args, CancellationToken.None)).AssertOk();
		Assert.True(output.ExitCode == 0, output.StdOut + output.StdErr);
		return output.StdOut.Trim();
	}
}

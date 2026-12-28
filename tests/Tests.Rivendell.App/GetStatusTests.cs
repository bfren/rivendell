// Rivendell: Unit Tests
// Copyright (c) bfren - licensed under https://mit.bfren.dev/2026

using System.Collections.Immutable;
using Rivendell.Bind;
using Rivendell.Data;
using Rivendell.Domain;
using static Rivendell.App.Tests.PublishFixture;

namespace Rivendell.App.Tests;

public class GetStatusTests
{
	[Fact]
	public async Task HandleAsync_Has_A_Row_For_Each_Part_And_The_Technical_Details()
	{
		// Arrange
		var deps = FakeDeps("3.50.4", "DiG 9.20.31");

		// Act
		var model = (await GetStatus.HandleAsync(deps, Ct)).AssertOk();

		// Assert
		Assert.Equal(
			["Rivendell", "Remote's version", "BIND", "Tunnel", "Home's address", "Providers let in", "Zones"],
			model.Rows.Select(x => x.Name));
		Assert.Equal("Checked 2026-12-19 12:00:00Z", model.Checked);
		Assert.Equal(("3.50.4", "DiG 9.20.31"), (model.Technical.Sqlite, model.Technical.Dig));
	}

	// the page is needed most when something is broken
	[Fact]
	public async Task HandleAsync_Describes_Everything_That_Failed()
	{
		// Arrange
		var broken = R.Fail("no {File}", "e_sqlite3");
		var deps = FakeDeps(broken, broken) with
		{
			Home = _ => broken.AsTask<Maybe<HomeSeen>>(),
			Zones = _ => broken.AsTask<ImmutableArray<Zone>>(),
			Pending = _ => broken.AsTask<ImmutableArray<DomainName>>(),
		};

		// Act
		var model = (await GetStatus.HandleAsync(deps, Ct)).AssertOk();

		// Assert
		Assert.Equal("unavailable: no e_sqlite3", model.Technical.Sqlite);
		Assert.Contains("no e_sqlite3", model.Rows[4].Details);
		Assert.Contains("no e_sqlite3", model.Rows[6].Details);
	}

	internal static StatusDeps FakeDeps(Result<string> sqlite, Result<string> dig) =>
		new(
			SqliteVersion: _ => sqlite.AsTask(),
			DigVersion: _ => dig.AsTask(),
			Found: () => SystemFound.Nothing with { At = Now },
			Home: _ => R.Wrap<Maybe<HomeSeen>>(M.None).AsTask(),
			Zones: _ => R.Wrap(ImmutableArray<Zone>.Empty).AsTask(),
			Pending: _ => R.Wrap(ImmutableArray<DomainName>.Empty).AsTask(),
			Seen: _ => M.None,
			Activity: (_, _, _) => R.Wrap(ImmutableArray<ActivityEntry>.Empty).AsTask(),
			Started: Now,
			Now: () => Now,
			TestHome: M.None,
			TestRemote: _ => R.Wrap(RemoteTest.Sent).AsTask());
}

using Rivendell.App;
using Wrap;

namespace Rivendell.App.Tests;

public class GetStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    private static StatusDeps FakeDeps(Result<string> sqlite, Result<string> dig) =>
        new(_ => Task.FromResult(sqlite), _ => Task.FromResult(dig), () => Now);

    private static StatusModel Unwrap(Result<StatusModel> result) =>
        result switch
        {
            Ok<StatusModel>(var model) => model,
            Failure f => throw new InvalidOperationException(f.Message),
        };

    [Fact]
    public async Task HandleAsync_Reports_Dependency_Values()
    {
        var result = await GetStatus.HandleAsync(FakeDeps("3.50.4", "DiG 9.20.31"), TestContext.Current.CancellationToken);

        var model = Unwrap(result);
        Assert.Equal("3.50.4", model.Sqlite);
        Assert.Equal("DiG 9.20.31", model.Dig);
        Assert.Equal(2026121902u, model.ExampleNextSerial);
        Assert.Equal(Now, model.RenderedAt);
    }

    [Fact]
    public async Task HandleAsync_Describes_A_Failed_Dependency()
    {
        var result = await GetStatus.HandleAsync(FakeDeps(R.Fail("no {File}", "e_sqlite3"), "DiG 9.20.31"), TestContext.Current.CancellationToken);

        Assert.Equal("unavailable: no e_sqlite3", Unwrap(result).Sqlite);
    }
}

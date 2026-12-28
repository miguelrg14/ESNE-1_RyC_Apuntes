using Chat.LoadTest;

namespace Chat.Core.Tests;

public sealed class LoadTestTests
{
    [Theory]
    [InlineData(50, 5)]
    [InlineData(95, 10)]
    [InlineData(99, 10)]
    [InlineData(0, 1)]
    [InlineData(100, 10)]
    public void Percentile_IsTheNearestRank(double percent, double expected)
    {
        Assert.Equal(expected, Percentiles.Of([1, 2, 3, 4, 5, 6, 7, 8, 9, 10], percent));
        Assert.Equal(0, Percentiles.Of([], percent));
    }

    [Fact]
    public async Task SmallRun_ReceivesEveryDelivery()
    {
        await using var test = new TestServer();

        LoadResult result = await LoadRun.RunAsync("127.0.0.1", test.Port, clients: 3, seconds: 1, rate: 4).WaitAsync(TestServer.Timeout);

        Assert.Equal(12, result.Sent);
        Assert.Equal(24, result.Expected);
        Assert.Equal(24, result.Received);
    }
}

using Buzzard.Models;
using Buzzard.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace Buzzard.Tests;

public class ClientBanStoreTests
{
    private const int ErrorRuleIndex = 0;
    private const int RequestRuleIndex = 1;

    private readonly FakeTimeProvider _timeProvider = new();

    [Fact]
    public void ExceedingMaxTrackedClients_EvictsLeastRecentlySeenClient()
    {
        var store = CreateStore(config => config.MaxTrackedClients = 2);
        RecordErrors(store, "203.0.113.1", 2);
        _timeProvider.Advance(TimeSpan.FromSeconds(1));
        RecordErrors(store, "203.0.113.2", 1);
        _timeProvider.Advance(TimeSpan.FromSeconds(1));
        RecordErrors(store, "203.0.113.3", 1);

        Assert.Equal(2, store.TrackedClientCount);
        RecordErrors(store, "203.0.113.1", 1);
        Assert.Null(store.FindBlockingRule("203.0.113.1"));
    }

    [Fact]
    public void ExceedingMaxTrackedClients_DoesNotEvictBannedClients()
    {
        var store = CreateStore(config => config.MaxTrackedClients = 1);
        RecordErrors(store, "203.0.113.1", 3);
        RecordErrors(store, "203.0.113.2", 3);

        Assert.Equal(1, store.TrackedClientCount);
        Assert.NotNull(store.FindBlockingRule("203.0.113.1"));
        Assert.Null(store.FindBlockingRule("203.0.113.2"));
    }

    [Fact]
    public void Cleanup_RemovesClientsWithoutErrorsInWindow()
    {
        var store = CreateStore();
        RecordErrors(store, "203.0.113.1", 1);

        _timeProvider.Advance(TimeSpan.FromSeconds(10));
        store.FindBlockingRule("198.51.100.20");

        Assert.Equal(0, store.TrackedClientCount);
    }

    [Fact]
    public void Cleanup_RemovesClientsWithoutRequestsInWindow()
    {
        var store = CreateStore();
        store.Record("203.0.113.1", RequestRuleIndex, "/test");

        _timeProvider.Advance(TimeSpan.FromSeconds(9));
        store.FindBlockingRule("198.51.100.20");
        Assert.Equal(1, store.TrackedClientCount);

        _timeProvider.Advance(TimeSpan.FromSeconds(1));
        store.FindBlockingRule("198.51.100.20");
        Assert.Equal(0, store.TrackedClientCount);
    }

    [Fact]
    public void Cleanup_RemovesClientsWithExpiredBans()
    {
        var store = CreateStore();
        RecordErrors(store, "203.0.113.1", 3);

        _timeProvider.Advance(TimeSpan.FromSeconds(599));
        store.FindBlockingRule("198.51.100.20");
        Assert.Equal(1, store.TrackedClientCount);

        _timeProvider.Advance(TimeSpan.FromSeconds(10));
        store.FindBlockingRule("198.51.100.20");
        Assert.Equal(0, store.TrackedClientCount);
    }

    [Fact]
    public void BanExpiry_LogsBlockedRequestCount()
    {
        var logger = new Mock<ILogger<ClientBanStore>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var store = CreateStore(logger: logger.Object);
        RecordErrors(store, "203.0.113.1", 3);
        store.FindBlockingRule("203.0.113.1");
        store.FindBlockingRule("203.0.113.1");

        _timeProvider.Advance(TimeSpan.FromSeconds(600));
        store.FindBlockingRule("203.0.113.1");

        logger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString() == "Client ban expired (Enforce) by errors: 203.0.113.1 2 requests during the ban"),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Theory]
    [InlineData(false, "by errors: 203.0.113.1 3 errors in 10s")]
    [InlineData(true, "by requests: 203.0.113.1 3 requests in 10s")]
    public void BanStart_LogsCountType(bool recordRequests, string expected)
    {
        var logger = new Mock<ILogger<ClientBanStore>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var store = CreateStore(logger: logger.Object);
        for (var i = 0; i < 3; i++)
        {
            store.Record("203.0.113.1", recordRequests ? RequestRuleIndex : ErrorRuleIndex, "/test");
        }

        logger.Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString()!.StartsWith($"Client ban started (Enforce) {expected},")),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(100, true)]
    public void Record_CountsWeight(int weight, bool banned)
    {
        var store = CreateStore();
        store.Record("203.0.113.1", ErrorRuleIndex, "/test", weight);

        Assert.Equal(banned, store.FindBlockingRule("203.0.113.1") is not null);
    }

    [Fact]
    public void FindBlockingRule_ReturnsEnforceRuleName()
    {
        var store = CreateStore();
        RecordErrors(store, "203.0.113.1", 3);

        Assert.Equal("errors", store.FindBlockingRule("203.0.113.1"));
    }

    [Fact]
    public void FindBlockingRule_IgnoresObserveRules()
    {
        var store = CreateStore(config => config.Rules[ErrorRuleIndex].Mode = ClientBanMode.Observe);
        RecordErrors(store, "203.0.113.1", 3);

        Assert.Null(store.FindBlockingRule("203.0.113.1"));
    }

    [Fact]
    public void BanByOneRule_DoesNotAffectOtherRules()
    {
        var store = CreateStore(config => config.Rules[ErrorRuleIndex].Mode = ClientBanMode.Observe);
        RecordErrors(store, "203.0.113.1", 3);
        for (var i = 0; i < 3; i++)
        {
            store.Record("203.0.113.1", RequestRuleIndex, "/test");
        }

        Assert.Equal("requests", store.FindBlockingRule("203.0.113.1"));
    }

    [Fact]
    public void Cleanup_KeepsClientsUntilLongestWindowPasses()
    {
        var store = CreateStore(config => config.Rules[RequestRuleIndex].WindowSeconds = 100);
        store.Record("203.0.113.1", RequestRuleIndex, "/test");

        _timeProvider.Advance(TimeSpan.FromSeconds(99));
        store.FindBlockingRule("198.51.100.20");
        Assert.Equal(1, store.TrackedClientCount);

        _timeProvider.Advance(TimeSpan.FromSeconds(10));
        store.FindBlockingRule("198.51.100.20");
        Assert.Equal(0, store.TrackedClientCount);
    }

    private ClientBanStore CreateStore(Action<ClientBanConfig>? configure = null, ILogger<ClientBanStore>? logger = null)
    {
        var config = new ClientBanConfig
        {
            Mode = ClientBanMode.Enforce,
            Rules =
            [
                new ClientBanRuleConfig { Name = "errors", Type = ClientBanRuleType.Error, Threshold = 3, WindowSeconds = 10, BanSeconds = 600 },
                new ClientBanRuleConfig { Name = "requests", Type = ClientBanRuleType.Request, Threshold = 3, WindowSeconds = 10, BanSeconds = 600 },
            ],
        };
        configure?.Invoke(config);
        return new ClientBanStore(Options.Create(config), _timeProvider, logger ?? NullLogger<ClientBanStore>.Instance);
    }

    private static void RecordErrors(ClientBanStore store, string clientIp, int count)
    {
        for (var i = 0; i < count; i++)
        {
            store.Record(clientIp, ErrorRuleIndex, "/test");
        }
    }
}

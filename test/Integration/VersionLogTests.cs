using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace Buzzard.Tests;

public class VersionLogTests
{
    [Fact]
    public async Task LogsVersionEvenWhenSettingsAreInvalid()
    {
        var logger = new Mock<ILogger>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var provider = new Mock<ILoggerProvider>();
        provider.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(logger.Object);

        await using var factory = BuzzardFactory.Create(
            "http://127.0.0.1:1",
            new Dictionary<string, string?> { ["Firewall:ClientBan:Mode"] = "Enforce" },
            services => services.AddSingleton(provider.Object));

        Assert.Throws<OptionsValidationException>(() => factory.Server);

        var expected = $"Buzzard version: {typeof(Program).Assembly.GetName().Version!.ToString(3)}";
        logger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString() == expected),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }
}

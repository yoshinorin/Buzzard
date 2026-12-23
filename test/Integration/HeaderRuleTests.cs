using Buzzard.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;

namespace Buzzard.Tests;

public class HeaderRuleTests : IAsyncLifetime
{
    private const string OldChromium = "\"Not?A_Brand\";v=\"99\", \"Chromium\";v=\"108\"";
    private const string NewChromium = "\"Not?A_Brand\";v=\"99\", \"Chromium\";v=\"130\"";

    private TestBackend _backend = null!;

    public async ValueTask InitializeAsync()
    {
        _backend = await TestBackend.StartAsync(_ => Task.CompletedTask);
    }

    public async ValueTask DisposeAsync()
    {
        await _backend.DisposeAsync();
    }

    [Theory]
    [InlineData(FirewallMode.Enforce, "/", OldChromium, 403)]
    [InlineData(FirewallMode.Enforce, "/", NewChromium, 200)]
    [InlineData(FirewallMode.Enforce, "/robots.txt", OldChromium, 200)]
    [InlineData(FirewallMode.Observe, "/", OldChromium, 200)]
    [InlineData(FirewallMode.Disabled, "/", OldChromium, 200)]
    public async Task AppliesConfiguredRule(FirewallMode mode, string path, string clientHints, int expected)
    {
        await using var factory = CreateFactory(new() { ["Mode"] = mode.ToString() });

        Assert.Equal(expected, await SendAsync(factory, path, clientHints));
    }

    [Fact]
    public async Task BlockedRequestsAreCountedByClientBan()
    {
        await using var factory = CreateFactory(new()
        {
            ["Mode"] = "Enforce",
        }, new()
        {
            ["Firewall:ClientBan:Mode"] = "Enforce",
            ["Firewall:ClientBan:Rules:0:Name"] = "errors",
            ["Firewall:ClientBan:Rules:0:Type"] = "Error",
            ["Firewall:ClientBan:Rules:0:Threshold"] = "1",
        });

        Assert.Equal(403, await SendAsync(factory, "/", OldChromium));
        Assert.Equal(403, await SendAsync(factory, "/", NewChromium));
    }

    [Theory]
    [InlineData("Rules:0:Name", "")]
    [InlineData("Rules:1:Name", "OLD-CHROMIUM")]
    [InlineData("Rules:1:Name", "without-conditions")]
    [InlineData("Rules:0:Conditions:0:Header", "")]
    [InlineData("Rules:0:Conditions:0:Exists", "true")]
    [InlineData("Rules:0:Conditions:0:Contains", "Chromium")]
    [InlineData("Rules:0:Conditions:0:Pattern", "(\\d+)")]
    [InlineData("Rules:0:Conditions:0:Brand", "")]
    [InlineData("Rules:0:Conditions:0:GreaterThanOrEqual", "120")]
    [InlineData("Rules:0:Conditions:1:Header", "Accept")]
    public async Task FailsToStartWithInvalidSetting(string key, string value)
    {
        await using var factory = CreateFactory(new() { ["Mode"] = "Enforce", [key] = value });

        Assert.Throws<OptionsValidationException>(() => factory.Server);
    }

    [Theory]
    [InlineData("Brand", "Chromium", null)]
    [InlineData("Contains", "Chromium", "120")]
    [InlineData("Contains", "", null)]
    [InlineData("Pattern", "(\\d+", "120")]
    [InlineData("Pattern", "\\d+", "120")]
    [InlineData("Pattern", "(?=Chrome)(\\d+)", "120")]
    public async Task FailsToStartWithInvalidCondition(string test, string value, string? lessThan)
    {
        await using var factory = BuzzardFactory.Create(_backend.Address, new Dictionary<string, string?>
        {
            ["Firewall:Header:Mode"] = "Enforce",
            ["Firewall:Header:Rules:0:Name"] = "invalid",
            ["Firewall:Header:Rules:0:Conditions:0:Header"] = "User-Agent",
            [$"Firewall:Header:Rules:0:Conditions:0:{test}"] = value,
            ["Firewall:Header:Rules:0:Conditions:0:LessThan"] = lessThan,
        });

        Assert.Throws<OptionsValidationException>(() => factory.Server);
    }

    [Fact]
    public async Task FailsToStartWithoutRules()
    {
        await using var factory = BuzzardFactory.Create(_backend.Address, new Dictionary<string, string?> { ["Firewall:Header:Mode"] = "Observe" });

        Assert.Throws<OptionsValidationException>(() => factory.Server);
    }

    private WebApplicationFactory<Program> CreateFactory(Dictionary<string, string?> headerSettings, Dictionary<string, string?>? extraSettings = null)
    {
        var settings = new Dictionary<string, string?>(extraSettings ?? [])
        {
            ["Firewall:Header:ExemptPaths:0"] = "/robots.txt",
            ["Firewall:Header:Rules:0:Name"] = "old-chromium",
            ["Firewall:Header:Rules:0:Conditions:0:Header"] = "Sec-CH-UA",
            ["Firewall:Header:Rules:0:Conditions:0:Brand"] = "Chromium",
            ["Firewall:Header:Rules:0:Conditions:0:LessThan"] = "120",
        };
        foreach (var (key, value) in headerSettings)
        {
            settings[$"Firewall:Header:{key}"] = value;
        }

        return BuzzardFactory.Create(_backend.Address, settings);
    }

    private static async Task<int> SendAsync(WebApplicationFactory<Program> factory, string path, string clientHints)
    {
        var context = await factory.Server.SendAsync(c =>
        {
            c.Request.Method = HttpMethods.Get;
            c.Request.Path = path;
            c.Request.Headers["Sec-CH-UA"] = clientHints;
        }, TestContext.Current.CancellationToken);
        return context.Response.StatusCode;
    }
}

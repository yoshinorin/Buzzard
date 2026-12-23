using System.Net;
using Buzzard.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Buzzard.Tests;

public class ClientBanTests : IAsyncLifetime
{
    private const string ClientIpHeader = "X-Test-Client-Ip";
    private const string ProxyIp = "10.0.0.1";
    private const string BannedClientIp = "203.0.113.10";
    private const string OtherClientIp = "198.51.100.20";

    private TestBackend _backend = null!;

    public async ValueTask InitializeAsync()
    {
        _backend = await TestBackend.StartAsync(_ => Task.CompletedTask);
    }

    public async ValueTask DisposeAsync()
    {
        await _backend.DisposeAsync();
    }

    [Fact]
    public async Task BansForwardedClientIpAfterFirewallRejections()
    {
        await using var factory = CreateFactory(ClientBanMode.Enforce);

        Assert.Equal(StatusCodes.Status403Forbidden, await SendAsync(factory, BannedClientIp, "/denied"));
        Assert.Equal(StatusCodes.Status403Forbidden, await SendAsync(factory, BannedClientIp, "/denied"));

        Assert.Equal(StatusCodes.Status403Forbidden, await SendAsync(factory, BannedClientIp, "/allowed"));
        Assert.Equal(StatusCodes.Status200OK, await SendAsync(factory, OtherClientIp, "/allowed"));
    }

    [Fact]
    public async Task DisabledMode_DoesNotBan()
    {
        await using var factory = CreateFactory(ClientBanMode.Disabled);

        await SendAsync(factory, BannedClientIp, "/denied");
        await SendAsync(factory, BannedClientIp, "/denied");

        Assert.Equal(StatusCodes.Status200OK, await SendAsync(factory, BannedClientIp, "/allowed"));
    }

    [Fact]
    public async Task BansForwardedClientIpAfterExcessiveExtensionlessRequests()
    {
        await using var factory = CreateFactory(ClientBanMode.Enforce, extraSettings: new()
        {
            ["Firewall:ClientBan:Rules:1:Name"] = "requests",
            ["Firewall:ClientBan:Rules:1:Type"] = "Request",
            ["Firewall:ClientBan:Rules:1:Threshold"] = "2",
        });

        Assert.Equal(StatusCodes.Status200OK, await SendAsync(factory, BannedClientIp, "/allowed.png"));
        Assert.Equal(StatusCodes.Status200OK, await SendAsync(factory, BannedClientIp, "/allowed.png"));
        Assert.Equal(StatusCodes.Status200OK, await SendAsync(factory, BannedClientIp, "/allowed"));
        Assert.Equal(StatusCodes.Status200OK, await SendAsync(factory, BannedClientIp, "/allowed"));

        Assert.Equal(StatusCodes.Status403Forbidden, await SendAsync(factory, BannedClientIp, "/allowed.png"));
        Assert.Equal(StatusCodes.Status200OK, await SendAsync(factory, OtherClientIp, "/allowed"));
    }

    [Fact]
    public async Task FailsToStartWithoutRules()
    {
        await using var factory = CreateFactory(ClientBanMode.Enforce, withRule: false, extraSettings: new()
        {
            ["Firewall:ClientBan:Threshold"] = "2",
        });

        Assert.Throws<OptionsValidationException>(() => factory.Server);
    }

    [Fact]
    public async Task StartsWithoutRulesWhenDisabled()
    {
        await using var factory = CreateFactory(ClientBanMode.Disabled, withRule: false);

        Assert.Equal(StatusCodes.Status200OK, await SendAsync(factory, BannedClientIp, "/allowed"));
    }

    [Fact]
    public async Task PathRuleWeight_BansOnSinglePathRuleMatch()
    {
        await using var factory = CreateFactory(ClientBanMode.Enforce, extraSettings: new()
        {
            ["Firewall:ClientBan:Rules:0:PathRuleWeight"] = "2",
        });

        Assert.Equal(StatusCodes.Status403Forbidden, await SendAsync(factory, BannedClientIp, "/denied"));

        Assert.Equal(StatusCodes.Status403Forbidden, await SendAsync(factory, BannedClientIp, "/allowed"));
        Assert.Equal(StatusCodes.Status200OK, await SendAsync(factory, OtherClientIp, "/allowed"));
    }

    [Theory]
    [InlineData("IPv4Prefix", "0")]
    [InlineData("IPv4Prefix", "33")]
    [InlineData("IPv6Prefix", "0")]
    [InlineData("IPv6Prefix", "129")]
    [InlineData("MaxTrackedClients", "0")]
    [InlineData("Rules:0:Threshold", "0")]
    [InlineData("Rules:0:WindowSeconds", "0")]
    [InlineData("Rules:0:BanSeconds", "0")]
    [InlineData("Rules:0:PathRuleWeight", "0")]
    [InlineData("Rules:0:Name", "")]
    [InlineData("Rules:0:Type", "")]
    [InlineData("Rules:0:Methods:0", "GET")]
    [InlineData("Rules:0:Extensions:0", "")]
    [InlineData("Rules:0:ExcludedQueryKeys:0", "_rsc")]
    [InlineData("Rules:1:Name", "ERRORS")]
    public async Task FailsToStartWithInvalidSetting(string key, string value)
    {
        await using var factory = CreateFactory(ClientBanMode.Enforce, extraSettings: new()
        {
            [$"Firewall:ClientBan:{key}"] = value,
        });

        Assert.Throws<OptionsValidationException>(() => factory.Server);
    }

    [Theory]
    [InlineData("CountedStatusCodes:0", "404")]
    [InlineData("PathRuleWeight", "2")]
    public async Task FailsToStartWithErrorSettingsOnRequestRule(string key, string value)
    {
        await using var factory = CreateFactory(ClientBanMode.Enforce, extraSettings: new()
        {
            ["Firewall:ClientBan:Rules:0:Type"] = "Request",
            [$"Firewall:ClientBan:Rules:0:{key}"] = value,
        });

        Assert.Throws<OptionsValidationException>(() => factory.Server);
    }

    private WebApplicationFactory<Program> CreateFactory(ClientBanMode mode, bool withRule = true, Dictionary<string, string?>? extraSettings = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ForwardedHeaders:ClientIpHeader"] = ClientIpHeader,
            ["Firewall:ClientBan:Mode"] = mode.ToString(),
        };
        if (withRule)
        {
            settings["Firewall:ClientBan:Rules:0:Name"] = "errors";
            settings["Firewall:ClientBan:Rules:0:Type"] = "Error";
            settings["Firewall:ClientBan:Rules:0:Threshold"] = "2";
        }
        foreach (var (key, value) in extraSettings ?? [])
        {
            settings[key] = value;
        }

        return BuzzardFactory.Create(_backend.Address, settings, services =>
        {
            var firewallConfig = new FirewallConfig();
            firewallConfig.Path.Deny.Contains.Add("/denied");
            services.RemoveAll<FirewallConfig>();
            services.RemoveAll<PathConfig>();
            services.RemoveAll<UserAgentConfig>();
            services.AddSingleton(firewallConfig);
            services.AddSingleton(firewallConfig.Path);
            services.AddSingleton(firewallConfig.UserAgent);
        });
    }

    private static async Task<int> SendAsync(WebApplicationFactory<Program> factory, string clientIp, string path)
    {
        var context = await factory.Server.SendAsync(c =>
        {
            c.Request.Method = HttpMethods.Get;
            c.Request.Path = path;
            c.Connection.RemoteIpAddress = IPAddress.Parse(ProxyIp);
            c.Request.Headers[ClientIpHeader] = clientIp;
        }, TestContext.Current.CancellationToken);
        return context.Response.StatusCode;
    }
}

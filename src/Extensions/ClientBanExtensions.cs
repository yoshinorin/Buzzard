using Buzzard.Middleware;
using Buzzard.Models;
using Buzzard.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Buzzard.Extensions;

public static class ClientBanExtensions
{
    public static IServiceCollection AddClientBan(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ClientBanConfig>()
            .Bind(configuration.GetSection("Firewall:ClientBan"))
            .Validate(
                config => config.MaxTrackedClients > 0
                    && config.GlobalSafetyThreshold > 0
                    && config.GlobalSafetyWindowSeconds > 0,
                "Firewall:ClientBan numeric settings must be greater than 0.")
            .Validate(
                config => config.IPv4Prefix is > 0 and <= 32 && config.IPv6Prefix is > 0 and <= 128,
                "Firewall:ClientBan:IPv4Prefix must be 1-32 and IPv6Prefix must be 1-128.")
            .Validate(
                config => config.Mode == ClientBanMode.Disabled || config.Rules.Length > 0,
                "Firewall:ClientBan:Rules must not be empty unless Mode is Disabled. Settings of v1 must be migrated to Rules.")
            .Validate(
                config => config.Rules.All(rule => !string.IsNullOrWhiteSpace(rule.Name))
                    && config.Rules.Select(rule => rule.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == config.Rules.Length,
                "Firewall:ClientBan:Rules names must be non-empty and unique.")
            .Validate(
                config => config.Rules.All(rule => rule.Type is not null),
                "Firewall:ClientBan:Rules Type must be Error or Request.")
            .Validate(
                config => config.Rules.All(rule => rule.Threshold > 0 && rule.WindowSeconds > 0 && rule.BanSeconds > 0 && rule.PathRuleWeight > 0),
                "Firewall:ClientBan:Rules numeric settings must be greater than 0.")
            .Validate(
                config => config.Rules.All(IsConsistentWithType),
                "Firewall:ClientBan:Rules must not set CountedStatusCodes or PathRuleWeight on Request rules, or Methods, Extensions or ExcludedQueryKeys on Error rules.");
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IClientBanStore, ClientBanStore>();

        return services;
    }

    public static WebApplication UseClientBan(this WebApplication app)
    {
        // Resolve options at startup so that invalid settings fail fast.
        var config = app.Services.GetRequiredService<IOptions<ClientBanConfig>>().Value;
        if (config.Mode == ClientBanMode.Disabled)
        {
            return app;
        }

        app.UseMiddleware<ClientBanMiddleware>();
        return app;
    }

    private static bool IsConsistentWithType(ClientBanRuleConfig rule) => rule.Type switch
    {
        ClientBanRuleType.Error => rule.Methods is null && rule.Extensions is null && rule.ExcludedQueryKeys.Length == 0,
        ClientBanRuleType.Request => rule.CountedStatusCodes is null && rule.PathRuleWeight == 1,
        _ => true,
    };
}

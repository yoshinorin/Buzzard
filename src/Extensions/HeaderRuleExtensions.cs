using Buzzard.Models;
using Buzzard.Services;
using Microsoft.Extensions.Options;

namespace Buzzard.Extensions;

public static class HeaderRuleExtensions
{
    public static IServiceCollection AddHeaderRules(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<HeaderConfig>()
            .Bind(configuration.GetSection("Firewall:Header"))
            .Validate(
                config => config.Mode == FirewallMode.Disabled || config.Rules.Length > 0,
                "Firewall:Header:Rules must not be empty unless Mode is Disabled.")
            .Validate(
                config => config.Rules.All(rule => !string.IsNullOrWhiteSpace(rule.Name))
                    && config.Rules.Select(rule => rule.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == config.Rules.Length,
                "Firewall:Header:Rules names must be non-empty and unique.")
            .Validate(
                config => config.Rules.All(rule => rule.Conditions.Length > 0),
                "Firewall:Header:Rules Conditions must not be empty.")
            .Validate(
                config => config.Rules.SelectMany(rule => rule.Conditions).All(IsValidCondition),
                "Firewall:Header:Rules Conditions must have Header and exactly one of Exists, Contains, Pattern or Brand. "
                    + "Pattern and Brand require LessThan or GreaterThanOrEqual, which must form a non-empty range and cannot be used with Exists or Contains.")
            .Validate(
                config => config.Rules.SelectMany(rule => rule.Conditions).All(condition => condition.Pattern is null || IsValidPattern(condition.Pattern)),
                "Firewall:Header:Rules Pattern must be a valid regular expression with a capture group, without lookarounds or backreferences.");
        services.AddSingleton<IHeaderValidator, HeaderValidator>();

        return services;
    }

    public static WebApplication ValidateHeaderRules(this WebApplication app)
    {
        // Resolve options before the host starts so that invalid settings fail fast.
        _ = app.Services.GetRequiredService<IOptions<HeaderConfig>>().Value;
        return app;
    }

    private static bool IsValidCondition(HeaderConditionConfig condition)
    {
        string?[] texts = [condition.Contains, condition.Pattern, condition.Brand];
        var testCount = texts.Count(text => text is not null) + (condition.Exists is null ? 0 : 1);
        if (string.IsNullOrWhiteSpace(condition.Header) || testCount != 1 || texts.Any(text => text is ""))
        {
            return false;
        }

        var extractsNumber = condition.Pattern is not null || condition.Brand is not null;
        var comparesNumber = condition.LessThan is not null || condition.GreaterThanOrEqual is not null;
        return extractsNumber == comparesNumber && !(condition.LessThan <= condition.GreaterThanOrEqual);
    }

    private static bool IsValidPattern(string pattern)
    {
        try
        {
            return HeaderValidator.CreatePattern(pattern).GetGroupNumbers().Length > 1;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}

using System.Globalization;
using System.Text.RegularExpressions;
using Buzzard.Models;
using Microsoft.Extensions.Options;

namespace Buzzard.Services;

public class HeaderValidator : IHeaderValidator
{
    // Brands are quoted because they may contain separators, e.g. "Not A;Brand";v="99".
    private static readonly Regex BrandPattern = CreatePattern("\"((?:[^\"\\\\]|\\\\.)*)\"\\s*;\\s*v\\s*=\\s*\"([0-9]+)");

    private readonly HeaderConfig _config;
    private readonly List<Rule> _rules;

    public HeaderValidator(IOptions<HeaderConfig> config)
    {
        _config = config.Value;
        _rules = _config.Mode == FirewallMode.Disabled
            ? []
            : _config.Rules
                .Select(rule => new Rule(
                    new HeaderRuleMatch($"Header:{rule.Name}", rule.Mode ?? _config.Mode),
                    rule.Conditions.Select(condition => new Condition(condition)).ToArray()))
                .Where(rule => rule.Match.Mode != FirewallMode.Disabled)
                .ToList();
    }

    public IEnumerable<HeaderRuleMatch> FindMatches(IHeaderDictionary headers)
    {
        return _rules
            .Where(rule => rule.Conditions.All(condition => condition.IsSatisfiedBy(headers)))
            .Select(rule => rule.Match);
    }

    public bool IsPathExempt(string path)
    {
        return _config.ExemptPaths.Contains(path);
    }

    // Header values are controlled by clients, so use the engine that guarantees linear time matching.
    public static Regex CreatePattern(string pattern) =>
        new(pattern, RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private sealed record Rule(HeaderRuleMatch Match, Condition[] Conditions);

    private sealed class Condition(HeaderConditionConfig config)
    {
        private readonly Regex? _pattern = config.Pattern is null ? null : CreatePattern(config.Pattern);

        public bool IsSatisfiedBy(IHeaderDictionary headers)
        {
            var value = headers[config.Header].ToString();
            if (config.Exists is { } exists)
            {
                return value.Length > 0 == exists;
            }

            if (config.Contains is not null)
            {
                return value.Contains(config.Contains, StringComparison.OrdinalIgnoreCase);
            }

            return ExtractNumber(value) is { } number
                && (config.LessThan is null || number < config.LessThan)
                && (config.GreaterThanOrEqual is null || number >= config.GreaterThanOrEqual);
        }

        private int? ExtractNumber(string value)
        {
            var text = _pattern is not null
                ? _pattern.Match(value).Groups[1].Value
                : BrandPattern.Matches(value)
                    .FirstOrDefault(match => match.Groups[1].Value.Equals(config.Brand, StringComparison.OrdinalIgnoreCase))
                    ?.Groups[2].Value;
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
        }
    }
}

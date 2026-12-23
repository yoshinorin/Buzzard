using Buzzard.Models;
using Buzzard.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Buzzard.Tests;

public class HeaderValidatorTests
{
    private const string ClientHints = "Sec-CH-UA";
    private const string Chrome130 = "\"Chromium\";v=\"130\", \"Google Chrome\";v=\"130\", \"Not?A_Brand\";v=\"99\"";

    [Theory]
    [InlineData(null, false, true)]
    [InlineData("", false, true)]
    [InlineData("en", false, false)]
    [InlineData(null, true, false)]
    [InlineData("en", true, true)]
    public void Exists_ChecksPresence(string? value, bool exists, bool expected)
    {
        Assert.Equal(expected, Matches(new() { Header = "Accept-Language", Exists = exists }, value));
    }

    [Theory]
    [InlineData("\"HeadlessChrome\";v=\"130\"", true)]
    [InlineData("\"headlesschrome\";v=\"130\"", true)]
    [InlineData(Chrome130, false)]
    [InlineData(null, false)]
    public void Contains_IsCaseInsensitive(string? value, bool expected)
    {
        Assert.Equal(expected, Matches(new() { Header = ClientHints, Contains = "HeadlessChrome" }, value));
    }

    [Theory]
    [InlineData("Mozilla/5.0 Chrome/119.0.0.0 Safari/537.36", true)]
    [InlineData("Mozilla/5.0 chrome/9.0", true)]
    [InlineData("Mozilla/5.0 Chrome/120.0.0.0 Safari/537.36", false)]
    [InlineData("Mozilla/5.0 Firefox/100.0", false)]
    [InlineData("Mozilla/5.0 Chrome/99999999999", false)]
    [InlineData(null, false)]
    public void Pattern_ComparesCapturedNumber(string? value, bool expected)
    {
        Assert.Equal(expected, Matches(new() { Header = "User-Agent", Pattern = "Chrome/(\\d+)", LessThan = 120 }, value));
    }

    [Theory]
    [InlineData(Chrome130, false)]
    [InlineData("\"Not?A_Brand\";v=\"8\", \"Chromium\";v=\"130\"", false)]
    [InlineData("\"Not?A_Brand\";v=\"99\", \"Chromium\";v=\"108\"", true)]
    [InlineData("\" Not A;Brand\";v=\"99\", \"Chromium\";v=\"108\"", true)]
    [InlineData("\"Not\\\"A,Brand\";v=\"99\", \"chromium\"; v=\"108.0.5359.71\"", true)]
    [InlineData("\"Not Chromium\";v=\"8\"", false)]
    [InlineData("Chromium 108", false)]
    [InlineData(null, false)]
    public void Brand_ComparesVersionOfNamedBrand(string? value, bool expected)
    {
        Assert.Equal(expected, Matches(new() { Header = ClientHints, Brand = "Chromium", LessThan = 120 }, value));
    }

    [Theory]
    [InlineData(88, false)]
    [InlineData(89, true)]
    [InlineData(119, true)]
    [InlineData(120, false)]
    public void Comparisons_FormHalfOpenRange(int version, bool expected)
    {
        var condition = new HeaderConditionConfig { Header = "User-Agent", Pattern = "Chrome/(\\d+)", GreaterThanOrEqual = 89, LessThan = 120 };

        Assert.Equal(expected, Matches(condition, $"Chrome/{version}.0"));
    }

    [Theory]
    [InlineData("Chrome/130.0", null, true)]
    [InlineData("Chrome/130.0", Chrome130, false)]
    [InlineData("Firefox/130.0", null, false)]
    public void Rule_RequiresAllConditions(string userAgent, string? clientHints, bool expected)
    {
        var validator = CreateValidator(FirewallMode.Enforce, new HeaderRuleConfig
        {
            Name = "chrome-without-client-hints",
            Conditions =
            [
                new() { Header = "User-Agent", Pattern = "Chrome/(\\d+)", GreaterThanOrEqual = 89 },
                new() { Header = ClientHints, Exists = false },
            ],
        });
        var headers = new HeaderDictionary { ["User-Agent"] = userAgent };
        if (clientHints is not null)
        {
            headers[ClientHints] = clientHints;
        }

        Assert.Equal(expected, validator.FindMatches(headers).Any());
    }

    [Fact]
    public void FindMatches_ReturnsMatchedRulesInOrderWithEffectiveMode()
    {
        var validator = CreateValidator(
            FirewallMode.Enforce,
            CreateRule("observed", FirewallMode.Observe),
            CreateRule("disabled", FirewallMode.Disabled),
            CreateRule("inherited", null));

        Assert.Equal(
            [new("Header:observed", FirewallMode.Observe), new("Header:inherited", FirewallMode.Enforce)],
            validator.FindMatches(new HeaderDictionary()));
    }

    [Fact]
    public void FindMatches_GlobalDisabled_IgnoresRuleModes()
    {
        var validator = CreateValidator(FirewallMode.Disabled, CreateRule("enforced", FirewallMode.Enforce));

        Assert.Empty(validator.FindMatches(new HeaderDictionary()));
    }

    [Theory]
    [InlineData("/robots.txt", true)]
    [InlineData("/ROBOTS.TXT", false)]
    [InlineData("/robots.txt/x", false)]
    public void IsPathExempt_MatchesExactly(string path, bool expected)
    {
        var validator = new HeaderValidator(Options.Create(new HeaderConfig { ExemptPaths = { "/robots.txt" } }));

        Assert.Equal(expected, validator.IsPathExempt(path));
    }

    private static bool Matches(HeaderConditionConfig condition, string? value)
    {
        var headers = new HeaderDictionary();
        if (value is not null)
        {
            headers[condition.Header] = value;
        }
        return CreateValidator(FirewallMode.Enforce, new HeaderRuleConfig { Name = "test", Conditions = [condition] })
            .FindMatches(headers)
            .Any();
    }

    private static HeaderRuleConfig CreateRule(string name, FirewallMode? mode) =>
        new() { Name = name, Mode = mode, Conditions = [new() { Header = "Accept-Language", Exists = false }] };

    private static HeaderValidator CreateValidator(FirewallMode mode, params HeaderRuleConfig[] rules) =>
        new(Options.Create(new HeaderConfig { Mode = mode, Rules = rules }));
}

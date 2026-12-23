using Buzzard.Models;

namespace Buzzard.Services;

public record HeaderRuleMatch(string Rule, FirewallMode Mode);

public interface IHeaderValidator
{
    IEnumerable<HeaderRuleMatch> FindMatches(IHeaderDictionary headers);
    bool IsPathExempt(string path);
}

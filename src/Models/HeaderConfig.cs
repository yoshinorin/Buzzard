namespace Buzzard.Models;

public class HeaderConfig
{
    public FirewallMode Mode { get; set; } = FirewallMode.Disabled;
    // Exact, case-sensitive match only, for the same reason as UserAgentConfig.ExemptPaths.
    public HashSet<string> ExemptPaths { get; set; } = new(StringComparer.Ordinal);
    public HeaderRuleConfig[] Rules { get; set; } = [];
}

public class HeaderRuleConfig
{
    public string Name { get; set; } = "";
    public FirewallMode? Mode { get; set; }
    public HeaderConditionConfig[] Conditions { get; set; } = [];
}

public class HeaderConditionConfig
{
    public string Header { get; set; } = "";
    public bool? Exists { get; set; }
    public string? Contains { get; set; }

    // Pattern or Brand extracts the number compared with LessThan and GreaterThanOrEqual.
    public string? Pattern { get; set; }
    public string? Brand { get; set; }
    public int? LessThan { get; set; }
    public int? GreaterThanOrEqual { get; set; }
}

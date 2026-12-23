namespace Buzzard.Services;

public interface IClientBanStore
{
    // Returns the name of the Enforce rule that bans the client, or null when the client is not blocked.
    string? FindBlockingRule(string clientKey);
    void Record(string clientKey, int ruleIndex, string path, int weight = 1);
}

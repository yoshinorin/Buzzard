using Buzzard.Models;
using Microsoft.Extensions.Options;

namespace Buzzard.Services;

public class ClientBanStore : IClientBanStore
{
    private const int MaxRecentPaths = 5;
    private const int MaxPathLength = 256;

    private readonly ClientBanConfig _config;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ClientBanStore> _logger;
    private readonly RuleSettings[] _rules;
    private readonly TimeSpan _cleanupInterval;
    private readonly TimeSpan _globalSafetyWindow;
    private readonly object _lock = new();
    private readonly Dictionary<string, ClientEntry> _clients = [];
    private readonly Dictionary<string, DateTimeOffset> _thresholdExceeded = [];
    private DateTimeOffset _lastCleanup;
    private bool _safetyActive;

    public ClientBanStore(IOptions<ClientBanConfig> config, TimeProvider timeProvider, ILogger<ClientBanStore> logger)
    {
        _config = config.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        _rules = _config.Rules.Select(rule => new RuleSettings(rule, _config.GetMode(rule))).ToArray();
        _cleanupInterval = _rules.Select(rule => rule.Window).DefaultIfEmpty(TimeSpan.FromSeconds(1)).Min();
        _globalSafetyWindow = TimeSpan.FromSeconds(_config.GlobalSafetyWindowSeconds);
        _lastCleanup = timeProvider.GetUtcNow();
    }

    public int TrackedClientCount
    {
        get
        {
            lock (_lock)
            {
                return _clients.Count;
            }
        }
    }

    public string? FindBlockingRule(string clientKey)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();
            CleanupIfDue(now);

            if (!_clients.TryGetValue(clientKey, out var entry))
            {
                return null;
            }

            string? blockingRule = null;
            for (var i = 0; i < _rules.Length; i++)
            {
                if (entry.States[i] is not { } state)
                {
                    continue;
                }

                ExpireBanIfDue(clientKey, _rules[i], state, now);
                if (!state.IsBanned(now))
                {
                    continue;
                }

                // Observe rules count the requests that would have been blocked.
                state.BlockedCount++;
                if (_rules[i].Mode == ClientBanMode.Enforce)
                {
                    blockingRule ??= _rules[i].Config.Name;
                }
            }
            return blockingRule;
        }
    }

    public void Record(string clientKey, int ruleIndex, string path, int weight = 1)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();
            CleanupIfDue(now);

            if (!_clients.TryGetValue(clientKey, out var entry))
            {
                if (!MakeRoomForNewClient())
                {
                    return;
                }
                entry = new ClientEntry(_rules.Length);
                _clients[clientKey] = entry;
            }

            var rule = _rules[ruleIndex];
            var state = entry.States[ruleIndex] ??= new RuleState();
            ExpireBanIfDue(clientKey, rule, state, now);
            if (state.IsBanned(now))
            {
                return;
            }

            entry.LastSeen = now;
            for (var i = 0; i < Math.Min(weight, rule.Config.Threshold); i++)
            {
                state.Counts.Enqueue(now);
            }
            // Counts beyond the threshold have no further effect, so cap them to bound memory usage while bans are suspended.
            while (state.Counts.Count > rule.Config.Threshold)
            {
                state.Counts.Dequeue();
            }
            state.RecentPaths.Enqueue(path.Length <= MaxPathLength ? path : path[..MaxPathLength]);
            if (state.RecentPaths.Count > MaxRecentPaths)
            {
                state.RecentPaths.Dequeue();
            }
            state.RemoveCountsBefore(now - rule.Window);

            if (state.Counts.Count < rule.Config.Threshold)
            {
                return;
            }

            _thresholdExceeded[clientKey] = now;
            UpdateSafety(now);
            if (_safetyActive)
            {
                return;
            }

            state.BannedUntil = now + rule.BanDuration;
            _logger.LogWarning(
                "Client ban started ({Mode}) by {Rule}: {Ip} {Count} {CountType} in {WindowSeconds}s, banned until {BannedUntil}, recent paths: {RecentPaths}",
                rule.Mode, rule.Config.Name, clientKey, state.Counts.Count, rule.CountType, rule.Config.WindowSeconds, state.BannedUntil, string.Join(", ", state.RecentPaths));
            state.Counts.Clear();
        }
    }

    private void CleanupIfDue(DateTimeOffset now)
    {
        if (now - _lastCleanup < _cleanupInterval)
        {
            return;
        }
        _lastCleanup = now;

        foreach (var (clientKey, entry) in _clients.ToList())
        {
            var active = false;
            for (var i = 0; i < _rules.Length; i++)
            {
                if (entry.States[i] is not { } state)
                {
                    continue;
                }

                ExpireBanIfDue(clientKey, _rules[i], state, now);
                state.RemoveCountsBefore(now - _rules[i].Window);
                active |= state.BannedUntil is not null || state.Counts.Count > 0;
            }
            if (!active)
            {
                _clients.Remove(clientKey);
            }
        }

        UpdateSafety(now);
    }

    private void ExpireBanIfDue(string clientKey, RuleSettings rule, RuleState state, DateTimeOffset now)
    {
        if (state.BannedUntil is not { } bannedUntil || bannedUntil > now)
        {
            return;
        }

        _logger.LogInformation(
            "Client ban expired ({Mode}) by {Rule}: {Ip} {BlockedCount} requests during the ban",
            rule.Mode, rule.Config.Name, clientKey, state.BlockedCount);
        state.BannedUntil = null;
        state.BlockedCount = 0;
    }

    private void UpdateSafety(DateTimeOffset now)
    {
        foreach (var (clientKey, exceededAt) in _thresholdExceeded.ToList())
        {
            if (exceededAt <= now - _globalSafetyWindow)
            {
                _thresholdExceeded.Remove(clientKey);
            }
        }

        var active = _thresholdExceeded.Count > _config.GlobalSafetyThreshold;
        if (active == _safetyActive)
        {
            return;
        }

        _safetyActive = active;
        if (active)
        {
            _logger.LogWarning(
                "Client ban safety activated: {ClientCount} clients exceeded the threshold in {GlobalSafetyWindowSeconds}s. New bans are suspended",
                _thresholdExceeded.Count, _config.GlobalSafetyWindowSeconds);
        }
        else
        {
            _logger.LogWarning("Client ban safety deactivated. New bans are resumed");
        }
    }

    private bool MakeRoomForNewClient()
    {
        if (_clients.Count < _config.MaxTrackedClients)
        {
            return true;
        }

        // Banned clients are never evicted so that a flood of new clients cannot lift bans.
        var oldest = _clients
            .Where(c => c.Value.States.All(state => state?.BannedUntil is null))
            .OrderBy(c => c.Value.LastSeen)
            .Select(c => c.Key)
            .FirstOrDefault();
        if (oldest is null)
        {
            return false;
        }

        _clients.Remove(oldest);
        return true;
    }

    private sealed class RuleSettings(ClientBanRuleConfig config, ClientBanMode mode)
    {
        public ClientBanRuleConfig Config { get; } = config;
        public ClientBanMode Mode { get; } = mode;
        public TimeSpan Window { get; } = TimeSpan.FromSeconds(config.WindowSeconds);
        public TimeSpan BanDuration { get; } = TimeSpan.FromSeconds(config.BanSeconds);
        public string CountType { get; } = config.Type == ClientBanRuleType.Request ? "requests" : "errors";
    }

    private sealed class ClientEntry(int ruleCount)
    {
        // Allocated on first use so that rules a client never matches cost nothing.
        public RuleState?[] States { get; } = new RuleState?[ruleCount];
        public DateTimeOffset LastSeen { get; set; }
    }

    private sealed class RuleState
    {
        public Queue<DateTimeOffset> Counts { get; } = new();
        public Queue<string> RecentPaths { get; } = new();
        public DateTimeOffset? BannedUntil { get; set; }
        public int BlockedCount { get; set; }

        public bool IsBanned(DateTimeOffset now) => BannedUntil > now;

        public void RemoveCountsBefore(DateTimeOffset threshold)
        {
            while (Counts.TryPeek(out var oldest) && oldest <= threshold)
            {
                Counts.Dequeue();
            }
        }
    }
}

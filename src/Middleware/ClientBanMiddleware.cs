using System.Net;
using System.Net.Sockets;
using Buzzard.Extensions;
using Buzzard.Models;
using Buzzard.Services;
using Microsoft.Extensions.Options;

namespace Buzzard.Middleware;

public class ClientBanMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ClientBanMiddleware> _logger;
    private readonly IClientBanStore _store;
    private readonly ClientBanConfig _config;
    private readonly RequestLogScope _requestLogScope;
    private readonly List<IPNetwork> _exemptNetworks;
    private readonly List<ErrorRule> _errorRules = [];
    private readonly List<RequestRule> _requestRules = [];

    public ClientBanMiddleware(
        RequestDelegate next,
        ILogger<ClientBanMiddleware> logger,
        IClientBanStore store,
        IOptions<ClientBanConfig> config,
        RequestLogScope requestLogScope)
    {
        _next = next;
        _logger = logger;
        _store = store;
        _config = config.Value;
        _requestLogScope = requestLogScope;
        _exemptNetworks = _config.ExemptNetworks.Select(ParseNetwork).ToList();
        for (var i = 0; i < _config.Rules.Length; i++)
        {
            var rule = _config.Rules[i];
            if (_config.GetMode(rule) == ClientBanMode.Disabled)
            {
                continue;
            }

            if (rule.Type == ClientBanRuleType.Request)
            {
                _requestRules.Add(new RequestRule(i, rule));
            }
            else
            {
                _errorRules.Add(new ErrorRule(i, rule));
            }
        }
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var ip = context.GetClientIpAddress();
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (_exemptNetworks.Any(network => network.Contains(ip)))
        {
            await _next(context);
            return;
        }

        var clientIp = ip.ToString();
        var clientKey = ToClientKey(ip);
        if (_store.FindBlockingRule(clientKey) is { } blockingRule)
        {
            var request = context.Extract();
            using (_requestLogScope.Begin(_logger, context, request, ("Rule", $"ClientBan:{blockingRule}")))
            {
                _logger.LogWarning(
                    "Request blocked by ClientBan: {Ip} {Method} {Path} {UserAgent}",
                    clientIp, request.Method, RequestLogScope.Truncate(request.Path), RequestLogScope.Truncate(request.UserAgent));
            }
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var path = context.Request.Path.Value ?? "";
        foreach (var rule in _requestRules)
        {
            if (rule.Matches(context.Request))
            {
                _store.Record(clientKey, rule.Index, path);
            }
        }

        await _next(context);

        // Forwarding failures are caused by the destination, not the client.
        if (context.GetForwarderErrorFeature() is not null)
        {
            return;
        }

        foreach (var rule in _errorRules)
        {
            if (rule.CountedStatusCodes.Contains(context.Response.StatusCode))
            {
                var weight = context.IsBlockedByPathRule() ? rule.Config.PathRuleWeight : 1;
                _store.Record(clientKey, rule.Index, path, weight);
            }
        }
    }

    private string ToClientKey(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        var prefix = ip.AddressFamily == AddressFamily.InterNetworkV6 ? _config.IPv6Prefix : _config.IPv4Prefix;
        if (prefix >= bytes.Length * 8)
        {
            return ip.ToString();
        }

        for (var i = 0; i < bytes.Length; i++)
        {
            var bits = Math.Clamp(prefix - i * 8, 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - bits));
        }
        return new IPNetwork(new IPAddress(bytes), prefix).ToString();
    }

    private static IPNetwork ParseNetwork(string value)
    {
        if (value.Contains('/'))
        {
            return IPNetwork.Parse(value);
        }

        var address = IPAddress.Parse(value);
        return new IPNetwork(address, address.GetAddressBytes().Length * 8);
    }

    private sealed class ErrorRule(int index, ClientBanRuleConfig config)
    {
        public int Index { get; } = index;
        public ClientBanRuleConfig Config { get; } = config;
        public HashSet<int> CountedStatusCodes { get; } = [.. config.CountedStatusCodes ?? ClientBanRuleConfig.DefaultCountedStatusCodes];
    }

    private sealed class RequestRule(int index, ClientBanRuleConfig config)
    {
        private readonly HashSet<string> _methods = new(config.Methods ?? ClientBanRuleConfig.DefaultMethods, StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _extensions = new(
            (config.Extensions ?? ClientBanRuleConfig.DefaultExtensions).Select(NormalizeExtension),
            StringComparer.OrdinalIgnoreCase);
        private readonly string[] _excludedQueryKeys = config.ExcludedQueryKeys;

        public int Index { get; } = index;

        public bool Matches(HttpRequest request)
        {
            if (!_methods.Contains(request.Method) || _excludedQueryKeys.Any(request.Query.ContainsKey))
            {
                return false;
            }

            if (_extensions.Count == 0)
            {
                return true;
            }

            var path = request.Path.Value ?? "";
            return _extensions.Contains(Path.GetExtension(path[(path.LastIndexOf('/') + 1)..]));
        }

        private static string NormalizeExtension(string extension) =>
            extension.Length == 0 || extension.StartsWith('.') ? extension : $".{extension}";
    }
}

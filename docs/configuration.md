# Configuration

This document describes all configuration options available in Buzzard.

## Example

Please see [development example](../src/appsettings.Development.json).

## Configuration Files

Buzzard uses ASP.NET Core's configuration system with the following precedence:

1. `appsettings.json` (base configuration)
2. `appsettings.{Environment}.json` (environment-specific, overwrites base)
3. Environment variables
4. Command line arguments

## Reverse Proxy Settings

Configure YARP reverse proxy in `appsettings.json`:

```json
"ReverseProxy": {
  "Routes": {
    "route1": {
      "ClusterId": "cluster1",
      "Match": { "Path": "{**catch-all}" }
    }
  },
  "Clusters": {
    "cluster1": {
      "Destinations": {
        "destination1": {
          "Address": "https://example.com/"
        }
      }
    }
  }
}
```

### Non-ASCII Request Headers

By default, YARP rejects request headers containing non-ASCII characters and returns `502 Bad Gateway`. For example, a request with `X-Test-Header: Tōkyō` fails with `HttpRequestException: Request headers must contain only ASCII characters.`

This affects deployments behind proxies or CDNs that add headers with non-ASCII values, such as Cloudflare's visitor location headers. To forward such headers, set `HttpClient.RequestHeaderEncoding` on each cluster:

```json
"Clusters": {
  "cluster1": {
    "HttpClient": { "RequestHeaderEncoding": "utf-8" },
    "Destinations": {
      "destination1": {
        "Address": "https://example.com/"
      }
    }
  }
}
```

**Note**: Make sure the backend accepts UTF-8 encoded header values.

See [YARP HTTP client configuration](https://learn.microsoft.com/aspnet/core/fundamentals/servers/yarp/http-client-config) for details.

## Client IP Settings

By default, Buzzard uses the IP address of the incoming connection as the client IP. Forwarded headers such as `X-Forwarded-For` are ignored because any client can send them.

When Buzzard runs behind other proxies (e.g. a CDN and a load balancer), configure which header contains the client IP and which proxies are trusted to set it:

```json
"ForwardedHeaders": {
  "ClientIpHeader": "X-Test-Client-Ip",
  "KnownProxies": ["10.0.0.1"],
  "KnownNetworks": ["10.0.0.0/8"],
  "DownstreamClientIpHeader": "X-Test-Downstream-Ip"
}
```

Configuration options:

- `ClientIpHeader`: Request header containing the client IP (e.g. `X-Forwarded-For`, or `CF-Connecting-IP` behind Cloudflare). If omitted, the connection IP is used.
- `KnownProxies`: IP addresses of proxies trusted to set `ClientIpHeader`. Optional.
- `KnownNetworks`: Networks in CIDR notation trusted to set `ClientIpHeader`. Optional.
- `DownstreamClientIpHeader`: Request header in which the client IP is sent to the destination. Any value sent by the client is replaced. If omitted, this header is not added.

When `KnownProxies` or `KnownNetworks` is configured, `ClientIpHeader` is used only when the connection comes from them. If neither is configured, `ClientIpHeader` is used for every connection and a warning is logged at startup. In this case, any client that can reach Buzzard directly can spoof its IP. When the header value is not a valid IP address, the connection IP is used. Invalid values in `KnownProxies` or `KnownNetworks` cause a startup error.

The client IP is used for request logs and the `X-Forwarded-For` header sent to the destination. YARP replaces any `X-Forwarded-For` sent by the client.

`ClientIpHeader` is forwarded to the destination with its original value. `X-Original-For` (the connection IP and port) is also added when the header is used. Because the client can send `ClientIpHeader` directly when it does not come through the trusted proxies, the destination should use `X-Forwarded-For` or `DownstreamClientIpHeader` instead.

**Note**: Trusting a header is only safe when clients cannot reach Buzzard without going through the trusted proxies. Restrict direct access at the network level.

See [Configure ASP.NET Core to work with proxy servers and load balancers](https://learn.microsoft.com/aspnet/core/host-and-deploy/proxy-load-balancer) for details.

## Firewall Settings

Configure firewall rules to allow/deny requests:

```json
"Firewall": {
  "Path": {
    "Allow": {
      "Contains": ["/health", "/status"],
      "StartsWith": ["/api/public"],
      "EndsWith": [".css", ".js", ".png", ".ico"]
    },
    "Deny": {
      "Contains": ["/admin", "/config", "/.env"],
      "StartsWith": ["/private/", "/internal/"],
      "EndsWith": [".bak", ".tmp", ".log"]
    }
  },
  "UserAgent": {
    "Deny": {
      "Contains": [
        "bad"
      ],
      "StartsWith": [
        "evil/"
      ],
      "EndsWith": [
        "bot"
      ]
    },
    "ExemptPaths": ["/robots.txt"]
  }
}
```

### User-Agent Exempt Paths

`UserAgent.ExemptPaths` lists paths where User-Agent rules are not applied. For example, exempting `/robots.txt` lets denied bots read it and follow its crawling rules.

- Paths are matched exactly and case-sensitively. `/robots.txt` does not exempt `/ROBOTS.TXT`, `/robots.txt/`, `/robots.txt;x` or `/robots.txt/x`.
- The query string is not part of the path, so `/robots.txt?x=1` is also exempt.
- Path rules are still applied to exempt paths.

### Header Rules

Blocks requests by any request header, for example headless browsers or old browser versions. Rules are applied after `Path` and `UserAgent` rules.

```json
"Firewall": {
  "Header": {
    "Mode": "Observe",
    "ExemptPaths": ["/robots.txt"],
    "Rules": [
      {
        "Name": "headless",
        "Conditions": [
          { "Header": "Sec-CH-UA", "Contains": "HeadlessChrome" }
        ]
      },
      {
        "Name": "old-chromium",
        "Conditions": [
          { "Header": "Sec-CH-UA", "Brand": "Chromium", "LessThan": 120 }
        ]
      },
      {
        "Name": "old-chrome-user-agent",
        "Conditions": [
          { "Header": "User-Agent", "Pattern": "Chrome/(\\d+)", "LessThan": 89 }
        ]
      },
      {
        "Name": "chrome-without-client-hints",
        "Mode": "Observe",
        "Conditions": [
          { "Header": "User-Agent", "Pattern": "Chrome/(\\d+)", "GreaterThanOrEqual": 89 },
          { "Header": "Sec-CH-UA", "Exists": false }
        ]
      }
    ]
  }
}
```

Configuration options:

- `Mode`: `Disabled` (default), `Observe` (logs requests that would be blocked without blocking them) or `Enforce` (blocks them with `403 Forbidden`). It is the default for every rule. When `Disabled`, all rules are disabled.
- `ExemptPaths`: Paths where header rules are not applied. Matched in the same way as [User-Agent Exempt Paths](#user-agent-exempt-paths), but configured separately.
- `Rules`: Required unless `Mode` is `Disabled`. A request is blocked when it matches any `Enforce` rule.

Rule options:

- `Name`: Name of the rule, shown in logs. Required and must be unique (case-insensitive).
- `Mode`: Overrides `Mode` for this rule.
- `Conditions`: Required. The rule matches when all conditions are satisfied.

Condition options (`Header` and exactly one of `Exists`, `Contains`, `Pattern` or `Brand` are required):

- `Header`: Header name, case-insensitive.
- `Exists`: `true` if the header must be present, `false` if it must be missing. An empty header is treated as missing.
- `Contains`: Text that the header must contain, case-insensitive.
- `Pattern`: Regular expression, case-insensitive. The first capture group of the first match is compared as an integer. Lookarounds and backreferences are not supported.
- `Brand`: Brand name in `Sec-CH-UA` or `Sec-CH-UA-Full-Version-List`, case-insensitive. Its major version is compared.
- `LessThan` / `GreaterThanOrEqual`: Comparison for `Pattern` or `Brand`. At least one is required. When both are set, both must be satisfied. When no number can be extracted, the condition is not satisfied.

Invalid settings cause a startup error.

**Note**:

- Headers can be spoofed by clients, so these rules only reduce unsophisticated bots.
- Firefox and Safari do not send `Sec-CH-UA`, and Chromium-based browsers send it only over HTTPS (since version 89). Do not block requests only because it is missing. A proxy in front of Buzzard may also remove it.
- `UserAgent.Allow` does not exempt requests from header rules.
- As with `ClientBan`, define `Rules` in a single configuration source because arrays are merged by index.

Matches are logged at `Warning` level with `Rule` set to `Header:<rule name>`, as `Request blocked by Header` or `Request would be blocked by Header` (`Observe`). `403` responses are also counted by [Client Ban](#client-ban) `Error` rules that count `403`.

Run new rules in `Observe` mode first and confirm that legitimate users are not detected before switching to `Enforce`.

### Client Ban

Temporarily blocks clients that exceed the conditions of any rule, for example clients that receive many error responses (scanners probing for files) or send many page requests (crawlers fetching every article).

```json
"Firewall": {
  "ClientBan": {
    "Mode": "Observe",
    "MaxTrackedClients": 10000,
    "GlobalSafetyThreshold": 10,
    "GlobalSafetyWindowSeconds": 60,
    "ExemptNetworks": ["192.0.2.0/24", "198.51.100.1"],
    "IPv4Prefix": 32,
    "IPv6Prefix": 64,
    "Rules": [
      {
        "Name": "errors",
        "Type": "Error",
        "CountedStatusCodes": [403, 404],
        "PathRuleWeight": 10,
        "Threshold": 10,
        "WindowSeconds": 10,
        "BanSeconds": 1800
      },
      {
        "Name": "slow-errors",
        "Type": "Error",
        "Threshold": 100,
        "WindowSeconds": 600,
        "BanSeconds": 86400
      },
      {
        "Name": "pages",
        "Type": "Request",
        "Mode": "Observe",
        "Methods": ["GET", "HEAD"],
        "Extensions": [""],
        "ExcludedQueryKeys": ["_rsc"],
        "Threshold": 30,
        "WindowSeconds": 60,
        "BanSeconds": 1800
      }
    ]
  }
}
```

Configuration options:

- `Mode`: `Disabled` (default), `Observe` (logs clients that would be banned without blocking them) or `Enforce` (blocks them). It is the default for every rule. When `Disabled`, the whole feature is disabled regardless of the rules.
- `MaxTrackedClients`: Maximum number of tracked clients (default: `10000`). When exceeded, the least recently seen client that is not banned by any rule is discarded.
- `GlobalSafetyThreshold` / `GlobalSafetyWindowSeconds`: When more than `GlobalSafetyThreshold` clients exceed the `Threshold` of any rule within `GlobalSafetyWindowSeconds` (defaults: `10` / `60`), Buzzard assumes an outage (e.g. the destination returning 404 for every page) rather than an attack and stops new bans of all rules until the count falls back. Existing bans are kept.
- `ExemptNetworks`: IP addresses or networks in CIDR notation that are never banned (e.g. monitoring services).
- `IPv4Prefix` / `IPv6Prefix`: Prefix length used to group clients (defaults: `32` / `64`). Errors and requests are counted, and bans are applied, per network of this size. An IPv6 `/64` is usually assigned to a single subscriber or device, so the default prevents evading bans by rotating addresses within it. Grouping IPv4 (e.g. `24`) is not recommended because it often includes unrelated users behind ISPs or carrier-grade NAT. Set `32` / `128` to track individual addresses. IPv4-mapped IPv6 addresses use `IPv4Prefix`. Must be `1`-`32` / `1`-`128`.
- `Rules`: Conditions that ban a client. Required unless `Mode` is `Disabled`. A client is banned when it reaches the `Threshold` of any rule, and each rule is counted and banned independently.

Rule options:

- `Name`: Name of the rule, shown in logs. Required and must be unique (case-insensitive).
- `Type`: Required. `Error` counts responses with `CountedStatusCodes`. `Request` counts requests matching `Methods`, `Extensions` and `ExcludedQueryKeys`.
- `Mode`: Overrides `Mode` for this rule (e.g. `Observe` to try a new rule while others are enforced, or `Disabled` to turn it off).
- `Threshold`: Number of errors or requests within `WindowSeconds` that bans a client (default: `20`).
- `WindowSeconds`: Sliding window for counting (default: `10`).
- `BanSeconds`: Ban duration in seconds (default: `600`). The ban ends at a fixed time and is not extended by requests during the ban.

`Error` rule options:

- `CountedStatusCodes`: Response status codes counted as errors (default: `[403, 404]`). `403` responses returned by the firewall itself are also counted.
- `PathRuleWeight`: Number of errors counted for a request blocked by a `Firewall:Path` rule (default: `1`). Set it to `Threshold` or more to ban a client on the first match (e.g. `/.env`, `/wp-login.php`). Requests blocked by `Firewall:UserAgent` rules are counted as `1`. It applies only when `403` is included in `CountedStatusCodes`.

`Request` rule options:

- `Methods`: HTTP methods to count, case-insensitive (default: `["GET", "HEAD"]`).
- `Extensions`: File extensions of the last path segment to count, case-insensitive (default: `[""]`). `""` means no extension, so by default `/articles/a/`, `/articles/a` and `/` are counted while `/thumb.png` and `/feeds/index.xml` are not, and pages with many images do not affect legitimate users. A path ending with `/` is treated as having no extension. The leading `.` is optional (`"html"` and `".html"` are the same). Set `[]` to count requests regardless of extension.
- `ExcludedQueryKeys`: Requests that have any of these query keys are not counted, case-insensitive (default: `[]`). For example, `["_rsc"]` excludes Next.js prefetch and client-side navigation requests.

Numeric options must be greater than `0`, and options of the other `Type` must not be set, otherwise Buzzard fails to start.

**Note**: Arrays in configuration are merged by index across configuration sources (e.g. `appsettings.json` and `appsettings.Production.json`). Define `Rules` in a single source to avoid unintended merges.

Behavior:

- Banned clients receive `403 Forbidden` while banned by an `Enforce` rule. Bans by `Observe` rules are only logged, and other rules keep counting.
- Responses are not counted when forwarding to the destination fails (e.g. `502` while the destination is down).
- The client IP is resolved as described in [Client IP Settings](#client-ip-settings). Configure it before enabling this feature behind a proxy, otherwise the proxy itself will be banned.
- State is kept in memory. It is lost on restart and is not shared between instances.
- Each rule keeps up to `Threshold` timestamps per client, so large thresholds increase memory usage up to `MaxTrackedClients`.

Logs:

| Level | Event |
|-------|-------|
| `Warning` | A client is banned (or would be banned by an `Observe` rule), with the rule name, the error or request count and recent paths counted by the rule. The client is shown as a network (e.g. `2001:db8::/64`) when grouped by `IPv4Prefix` / `IPv6Prefix` |
| `Information` | A ban expires, with the rule name and the number of requests received during the ban |
| `Warning` | A request is blocked by a ban, with the same fields as request logs and `Rule` set to `ClientBan:<rule name>` |
| `Warning` | The safety mechanism is activated or deactivated |

Expired bans are processed while handling requests, so the expiry log may be delayed until the next request.

Recommended rollout: run new rules in `Observe` mode for a few days, confirm that legitimate users are not detected, adjust `Threshold` if needed, then switch to `Enforce`.

#### Migrating from v1

v2 moves the counting settings into `Rules`. Settings in the v1 format are not read, and Buzzard fails to start when `Mode` is not `Disabled` and `Rules` is empty.

| v1 | v2 |
|----|----|
| `CountedStatusCodes`, `Threshold`, `WindowSeconds`, `BanSeconds`, `PathRuleWeight` | A rule with `"Type": "Error"` |
| `RequestCount` with `"Enabled": true` (`Methods`, `Extensions`, `ExcludedQueryKeys`) | A rule with `"Type": "Request"`, with the same `Threshold`, `WindowSeconds` and `BanSeconds` as the error rule to keep the v1 behavior |
| `RequestCount` with `"Enabled": false` | Remove it |
| `Rule` of blocked request logs: `ClientBan` | `ClientBan:<rule name>` |
| Ban logs: `Client ban started (Enforce): ...` | `Client ban started (Enforce) by <rule name>: ...` (also for `Client ban expired`) |

For example, this v1 configuration:

```json
"ClientBan": {
  "Mode": "Enforce",
  "CountedStatusCodes": [403, 404],
  "Threshold": 10,
  "WindowSeconds": 10,
  "BanSeconds": 1800,
  "RequestCount": { "Enabled": true, "ExcludedQueryKeys": ["_rsc"] }
}
```

becomes:

```json
"ClientBan": {
  "Mode": "Enforce",
  "Rules": [
    { "Name": "errors", "Type": "Error", "CountedStatusCodes": [403, 404], "Threshold": 10, "WindowSeconds": 10, "BanSeconds": 1800 },
    { "Name": "requests", "Type": "Request", "ExcludedQueryKeys": ["_rsc"], "Threshold": 10, "WindowSeconds": 10, "BanSeconds": 1800 }
  ]
}
```

## Request Logging Settings

Each request is logged once. Blocked requests are logged at `Warning`, forwarding failures at `Error`, and other requests at `Information` after the response is produced.

```json
"RequestLogging": {
  "MaskedQueryKeys": ["token", "access_token", "api_key", "apikey", "key", "password", "secret"],
  "MaskedHeaders": ["Authorization", "Proxy-Authorization", "Cookie", "X-Api-Key", "X-Auth-Token"]
}
```

Configuration options:

- `MaskedQueryKeys`: Query parameter names whose values are replaced with `***` in logs (case-insensitive). If omitted, the keys shown above are used. Set `[]` to disable masking.
- `MaskedHeaders`: Request header names whose values are replaced with `***` in logs (case-insensitive). If omitted, the headers shown above are used. Set `[]` to disable masking.

Fields added to request logs:

| Field | Description |
|-------|-------------|
| `Host` | Request host |
| `QueryString` | Query string with masked values |
| `Rule` | Matched rule for blocked requests (e.g. `Path.Deny.Contains:/admin`) |
| `StatusCode` | Response status code |
| `ElapsedMs` | Processing time in milliseconds |
| `ForwarderError` | YARP forwarder error type when forwarding failed |
| `Header.<name>` | Every request header, with the name in lowercase (e.g. `Header.cf-ray`). Values of `MaskedHeaders` are replaced with `***` |

ASP.NET Core also adds `TraceId`, `SpanId`, `ParentId`, `RequestId`, `RequestPath` and `ConnectionId` to every log. `TraceId` follows the incoming `traceparent` header.

Path, User-Agent, query string and header values in logs are truncated to 1024 characters.

**Note**: Request headers may contain personal data (e.g. Cloudflare's `CF-IPCity`, `CF-IPLatitude`, `CF-IPLongitude`, `CF-Postal-Code`). Review your log retention policy accordingly.

## OpenTelemetry Settings

Buzzard supports OpenTelemetry for observability (tracing, metrics, and logs). Configure it in `appsettings.json`:

```json
"OpenTelemetry": {
  "ServiceName": "Buzzard",
  "ServiceNameSpace": "Buzzard",
  "ServiceVersion": "1.0.0",
  "Environment": "development",
  "OtlpEndpoint": "http://localhost:4317",
  "Headers": "Authorization=Basic {base64-encoded-credentials}"  // If you need
}
```

Configuration options:

- `ServiceName`: Name of your service (default: "buzzard")
- `ServiceNameSpace`: Service namespace for grouping (default: "")
- `ServiceVersion`: Version of your service (default: "1.0.0")
- `Environment`: Environment identifier (default: "development")
- `OtlpEndpoint`: OTLP collector endpoint URL (required - if not set, OpenTelemetry is disabled)
- `Headers`: Additional headers for authentication (default: "")

**Note**: If `OtlpEndpoint` is not configured, OpenTelemetry setup will be skipped and a message will be logged.

## Environment-Specific Configuration

### Development vs Production Settings

ASP.NET Core automatically loads environment-specific configuration files:

1. `appsettings.json` (base configuration)
2. `appsettings.{Environment}.json` (environment-specific, overwrites base)
3. Environment variables
4. Command line arguments

### Running in Different Environments

#### Development (default):

```bash
dotnet run
# Loads: appsettings.json + appsettings.Development.json
```

#### Production:

```bash
ASPNETCORE_ENVIRONMENT=Production dotnet run
# Loads: appsettings.json + appsettings.Production.json
```

## Port Configuration

### Development

Port configuration is handled by `Properties/launchSettings.json` (Visual Studio/dotnet run only).

### Production

`launchSettings.json` is **not used in production**. Configure ports using:

#### 1. Environment variables (recommended):

```bash
export ASPNETCORE_URLS="https://+:443;http://+:80"
dotnet Buzzard.dll
```

#### 2. Command line arguments:

```bash
dotnet Buzzard.dll --urls "https://+:443;http://+:80"
```

#### 3. appsettings.Production.json:

```json
{
    "Kestrel": {
    "Endpoints": {
        "Http": { "Url": "http://+:80" },
        "Https": { "Url": "https://+:443" }
    }
    }
}
```

## Configuration Changes

- Configuration changes in `appsettings.json` require server restart
- No rebuild needed for configuration changes
- Configuration files are not hot-reloaded in ASP.NET Core by default

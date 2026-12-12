using System.Text.Json.Nodes;

namespace CyreneClassIslandConnector.Services;

/// <summary>
/// CCIC 协议常量与消息构造工具。
/// </summary>
public static class CCICProtocol
{
    public const string ServerName = "ccic";
    public const string PluginId = "cyrene.ccic";
    public const string UriScheme = "classisland";
    public const string UriDomainPlugins = "plugins";
    public const string UriPathPrefix = "ccic";
    public const int Version = Models.CCICSettings.ProtocolVersion;

    public static readonly string[] Capabilities =
    [
        "ping",
        "getTodayLessons",
        "getCurrent",
        "notify",
        "broadcast",
        "getStatus"
    ];

    public static JsonObject Ok(string? id, JsonNode? result) => new()
    {
        ["type"] = "response",
        ["id"] = id,
        ["ok"] = true,
        ["result"] = result
    };

    public static JsonObject Fail(string? id, string code, string message) => new()
    {
        ["type"] = "response",
        ["id"] = id,
        ["ok"] = false,
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message
        }
    };

    public static JsonObject Event(string name, JsonNode? data) => new()
    {
        ["type"] = "event",
        ["event"] = name,
        ["data"] = data
    };

    public static JsonObject Welcome(string instanceId) => new()
    {
        ["type"] = "welcome",
        ["server"] = ServerName,
        ["serverVersion"] = typeof(CCICProtocol).Assembly.GetName().Version?.ToString() ?? "1.0.0.0",
        ["protocol"] = Version,
        ["instanceId"] = instanceId,
        ["capabilities"] = new JsonArray(Capabilities.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
        ["heartbeatInterval"] = 15
    };

    public static JsonObject Error(string code, string message) => new()
    {
        ["code"] = code,
        ["message"] = message
    };
}

/// <summary>
/// 客户端标识规范化。
/// </summary>
public static class CCICClientIds
{
    public const string CyTime = "cytime";
    public const string CyreneNameRoller = "cyrenenr";
    public const string CyreneDesktop = "cyrene-desktop";

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "unknown";
        }

        var value = raw.Trim().ToLowerInvariant();
        return value switch
        {
            "cytime" or "cyrene-time" => CyTime,
            "cyrenenr" or "nameroller" or "cyrene-nameroller" or "cyrene-nr" => CyreneNameRoller,
            "cyrene-desktop" or "cyrenedesktop" => CyreneDesktop,
            _ => value
        };
    }

    public static string DisplayName(string id) => id switch
    {
        CyTime => "昔时 CyTime",
        CyreneNameRoller => "昔涟の随机点名器",
        CyreneDesktop => "Cyrene 桌面端",
        _ => id
    };
}

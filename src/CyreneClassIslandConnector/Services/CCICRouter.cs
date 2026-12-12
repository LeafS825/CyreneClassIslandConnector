using System.Text.Json;
using System.Text.Json.Nodes;

namespace CyreneClassIslandConnector.Services;

/// <summary>
/// CCIC 方法路由：把协议方法映射到 ClassIsland 的能力。
/// </summary>
public class CCICRouter
{
    private readonly CCICLessonQueryService _lessons;
    private readonly CCICNotificationService _notifications;
    private readonly CCICBroadcastService _broadcasts;
    private readonly CCICSettingsService _settings;
    private readonly Func<JsonObject> _statusFactory;

    public CCICRouter(
        CCICLessonQueryService lessons,
        CCICNotificationService notifications,
        CCICBroadcastService broadcasts,
        CCICSettingsService settings,
        Func<JsonObject> statusFactory)
    {
        _lessons = lessons;
        _notifications = notifications;
        _broadcasts = broadcasts;
        _settings = settings;
        _statusFactory = statusFactory;
    }

    /// <summary>
    /// 处理一条请求，返回响应信封。
    /// </summary>
    public async Task<JsonObject> HandleAsync(string? id, string method, JsonNode? parameters, string clientId)
    {
        try
        {
            return method switch
            {
                "ping" or "heartbeat" => CCICProtocol.Ok(id, HandlePing(clientId)),
                "hello" or "handshake" => CCICProtocol.Ok(id, HandleHello(clientId, parameters)),
                "getTodayLessons" => CCICProtocol.Ok(id, _lessons.GetTodayLessons()),
                "getCurrent" => CCICProtocol.Ok(id, _lessons.GetCurrent()),
                "notify" => await HandleNotifyAsync(id, parameters, clientId).ConfigureAwait(false),
                "broadcast" => await HandleBroadcastAsync(id, parameters, clientId).ConfigureAwait(false),
                "getStatus" => CCICProtocol.Ok(id, _statusFactory()),
                _ => CCICProtocol.Fail(id, "METHOD_NOT_FOUND", $"未知方法：{method}")
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CCIC] 处理 {method} 失败：{ex}");
            return CCICProtocol.Fail(id, "INTERNAL_ERROR", ex.Message);
        }
    }

    private JsonObject HandlePing(string clientId) => new()
    {
        ["pong"] = true,
        ["server"] = CCICProtocol.ServerName,
        ["protocol"] = CCICProtocol.Version,
        ["client"] = clientId,
        ["serverTime"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
        ["state"] = _lessons.GetCurrent()["state"]?.GetValue<string>() ?? "none"
    };

    private JsonObject HandleHello(string clientId, JsonNode? parameters)
    {
        var capabilities = new JsonArray();
        if (_settings.Settings.AcceptNotifications)
        {
            capabilities.Add("notify");
        }

        if (_settings.Settings.AcceptBroadcasts)
        {
            capabilities.Add("broadcast");
        }

        capabilities.Add("getTodayLessons");
        capabilities.Add("getCurrent");
        capabilities.Add("getStatus");

        return new JsonObject
        {
            ["server"] = CCICProtocol.ServerName,
            ["protocol"] = CCICProtocol.Version,
            ["client"] = clientId,
            ["capabilities"] = capabilities,
            ["serverTime"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        };
    }

    private async Task<JsonObject> HandleNotifyAsync(string? id, JsonNode? parameters, string clientId)
    {
        if (!_settings.Settings.AcceptNotifications)
        {
            return CCICProtocol.Fail(id, "NOTIFICATIONS_DISABLED", "昔连当前不接受来自客户端的通知请求。");
        }

        var request = ParseNotifyParameters(parameters, clientId);
        if (string.IsNullOrWhiteSpace(request.Content))
        {
            return CCICProtocol.Fail(id, "INVALID_PARAMETER", "content 不能为空。");
        }

        var wait = ReadBool(parameters, "wait") ?? false;
        var result = await _notifications.NotifyAsync(request, wait).ConfigureAwait(false);
        return CCICProtocol.Ok(id, result);
    }

    private async Task<JsonObject> HandleBroadcastAsync(string? id, JsonNode? parameters, string clientId)
    {
        if (!_settings.Settings.AcceptBroadcasts)
        {
            return CCICProtocol.Fail(id, "BROADCASTS_DISABLED", "昔连当前不接受来自客户端的广播请求。");
        }

        var signal = ReadString(parameters, "signal") ?? ReadString(parameters, "name") ?? "";
        if (string.IsNullOrWhiteSpace(signal))
        {
            return CCICProtocol.Fail(id, "INVALID_PARAMETER", "signal 不能为空。");
        }

        var ok = await _broadcasts.BroadcastAsync(signal).ConfigureAwait(false);
        return CCICProtocol.Ok(id, new JsonObject
        {
            ["signal"] = signal,
            ["delivered"] = ok,
            ["source"] = clientId,
            ["time"] = DateTime.Now.ToString("HH:mm:ss")
        });
    }

    private CCICNotificationRequest ParseNotifyParameters(JsonNode? parameters, string clientId)
    {
        return new CCICNotificationRequest
        {
            Title = ReadString(parameters, "title") ?? "抽取结果",
            TitleDuration = ReadInt(parameters, "titleDuration") ?? ReadInt(parameters, "titleSeconds") ?? 5,
            Content = ReadString(parameters, "content") ?? "",
            ContentDuration = ReadInt(parameters, "contentDuration") ?? ReadInt(parameters, "contentSeconds") ?? 20,
            Speech = ReadBool(parameters, "speech") ?? false,
            Emphasize = ReadBool(parameters, "emphasize") ?? _settings.Settings.EmphasizeByDefault,
            Topmost = ReadBool(parameters, "topmost") ?? false,
            Source = CCICClientIds.Normalize(ReadString(parameters, "source") ?? clientId)
        };
    }

    internal static string? ReadString(JsonNode? node, string name)
    {
        var value = node?[name];
        if (value == null)
        {
            return null;
        }

        try
        {
            return value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString();
        }
        catch
        {
            return null;
        }
    }

    internal static int? ReadInt(JsonNode? node, string name)
    {
        var value = node?[name];
        if (value == null)
        {
            return null;
        }

        try
        {
            return value.GetValueKind() switch
            {
                JsonValueKind.Number => (int)value.GetValue<double>(),
                JsonValueKind.String => int.TryParse(value.GetValue<string>(), out var parsed) ? parsed : null,
                _ => null
            };
        }
        catch
        {
            return null;
        }
    }

    internal static bool? ReadBool(JsonNode? node, string name)
    {
        var value = node?[name];
        if (value == null)
        {
            return null;
        }

        try
        {
            return value.GetValueKind() switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => bool.TryParse(value.GetValue<string>(), out var parsed) ? parsed : null,
                JsonValueKind.Number => value.GetValue<double>() != 0,
                _ => null
            };
        }
        catch
        {
            return null;
        }
    }
}

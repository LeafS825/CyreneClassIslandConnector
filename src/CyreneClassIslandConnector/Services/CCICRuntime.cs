using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Services;
using CyreneClassIslandConnector.Models;
using CyreneClassIslandConnector.Services.Transport;
using Microsoft.Extensions.Hosting;

namespace CyreneClassIslandConnector.Services;

/// <summary>
/// 昔连运行时状态，供 Dock 组件与设置页绑定。
/// </summary>
public class CCICStatus : INotifyPropertyChanged
{
    private bool _webSocketRunning;
    private int _webSocketPort;
    private bool _grpcRunning;
    private int _grpcPort;
    private int _sessionCount;
    private string _lastError = "";
    private string _lastHeartbeat = "";
    private string _clients = "";

    public bool WebSocketRunning
    {
        get => _webSocketRunning;
        set => Set(ref _webSocketRunning, value);
    }

    public int WebSocketPort
    {
        get => _webSocketPort;
        set => Set(ref _webSocketPort, value);
    }

    public bool GrpcRunning
    {
        get => _grpcRunning;
        set => Set(ref _grpcRunning, value);
    }

    public int GrpcPort
    {
        get => _grpcPort;
        set => Set(ref _grpcPort, value);
    }

    public int SessionCount
    {
        get => _sessionCount;
        set => Set(ref _sessionCount, value);
    }

    public string LastError
    {
        get => _lastError;
        set => Set(ref _lastError, value);
    }

    public string LastHeartbeat
    {
        get => _lastHeartbeat;
        set => Set(ref _lastHeartbeat, value);
    }

    public string Clients
    {
        get => _clients;
        set => Set(ref _clients, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        OnPropertyChanged(name);
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        var handler = PropertyChanged;
        if (handler == null)
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            handler(this, new PropertyChangedEventArgs(name));
        }
        else
        {
            Dispatcher.UIThread.Post(() => handler(this, new PropertyChangedEventArgs(name)));
        }
    }
}

/// <summary>
/// 昔连运行时：负责启动各通道、分发协议消息、维护端点公告。
/// </summary>
public class CCICRuntime : IHostedService
{
    private readonly CCICSettingsService _settingsService;
    private readonly CCICLessonQueryService _lessonQuery;
    private readonly CCICRouter _router;
    private readonly CCICNotificationService _notificationService;
    private readonly IUriNavigationService _uriNavigation;
    private readonly ILessonsService _lessonsService;

    private readonly Dictionary<string, DateTime> _heartbeats = new();
    private WebSocketServer? _webSocket;
    private string _instanceId = "";
    private bool _started;
    private bool _uriRegistered;

    public CCICRuntime(
        CCICSettingsService settingsService,
        CCICLessonQueryService lessonQuery,
        CCICNotificationService notificationService,
        CCICBroadcastService broadcastService,
        IUriNavigationService uriNavigation,
        ILessonsService lessonsService)
    {
        _settingsService = settingsService;
        _lessonQuery = lessonQuery;
        _notificationService = notificationService;
        _uriNavigation = uriNavigation;
        _lessonsService = lessonsService;
        var router = new CCICRouter(lessonQuery, notificationService, broadcastService, settingsService, BuildStatusJson);
        _router = router;
        _notificationService.NotificationCompleted += OnNotificationCompleted;
        _lessonsService.CurrentTimeStateChanged += OnLessonStateChanged;
    }

    /// <summary>运行时状态。</summary>
    public CCICStatus Status { get; } = new();

    /// <summary>
    /// 服务端事件（JSON 信封），供 gRPC 事件流等非 WebSocket 通道复用。
    /// </summary>
    public event Action<string>? EventRaised;

    /// <summary>端点信息（含实际端口）。</summary>
    public CCICEndpointInfo Endpoint { get; } = new();

    /// <summary>端点公告文件路径。</summary>
    public static string EndpointFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CyreneClassIslandConnector", "endpoint.json");

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_started)
        {
            return Task.CompletedTask;
        }

        _started = true;
        _instanceId = Guid.NewGuid().ToString("N");
        var settings = _settingsService.Settings;

        Endpoint.Server = CCICProtocol.ServerName;
        Endpoint.Version = CCICProtocol.Version;
        Endpoint.InstanceId = _instanceId;
        Endpoint.ProcessId = Environment.ProcessId;
        Endpoint.StartedAt = DateTime.Now;
        Endpoint.Platform = Environment.OSVersion.ToString();

        if (settings.EnableWebSocket)
        {
            StartWebSocket(settings);
        }

        if (settings.EnableGrpc)
        {
            StartGrpc(settings);
        }

        if (settings.EnableUri)
        {
            RegisterUri();
        }

        PublishEndpoint();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _started = false;
        if (_webSocket != null)
        {
            await _webSocket.DisposeAsync().ConfigureAwait(false);
            _webSocket = null;
        }

        _grpcHost?.Dispose();
        _grpcHost = null;

        Status.WebSocketRunning = false;
        Status.GrpcRunning = false;
        Status.SessionCount = 0;
        TryDeleteEndpointFile();
    }

    /// <summary>按当前设置重启各通道。</summary>
    public async Task RestartAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        await StartAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private void StartWebSocket(CCICSettings settings)
    {
        try
        {
            _webSocket = WebSocketServer.BindWithFallback(settings.WebSocketPort, settings.PortProbeRange,
                out var port, out var failed);
            _webSocket.TextMessageReceived += OnTextMessageAsync;
            _webSocket.SessionOpened += OnSessionOpenedAsync;
            _webSocket.SessionClosed += OnSessionClosed;
            _webSocket.Log += message => Debug.WriteLine($"[CCIC] {message}");
            _webSocket.Start();

            Endpoint.WebSocketEnabled = true;
            Endpoint.WebSocketPort = port;
            Status.WebSocketRunning = true;
            Status.WebSocketPort = port;
            Status.LastError = failed.Count > 0
                ? $"起始端口 {settings.WebSocketPort} 被占用，已改用 {port}。"
                : "";
        }
        catch (Exception ex)
        {
            Status.WebSocketRunning = false;
            Status.LastError = $"WebSocket 启动失败：{ex.Message}";
            Debug.WriteLine($"[CCIC] WebSocket 启动失败：{ex}");
        }
    }

    private void StartGrpc(CCICSettings settings)
    {
        var host = GrpcHost.TryStart(settings.GrpcPort, settings.PortProbeRange, _router, _instanceId, this, out var port, out var error);
        if (host != null)
        {
            _grpcHost = host;
            Endpoint.GrpcEnabled = true;
            Endpoint.GrpcPort = port;
            Status.GrpcRunning = true;
            Status.GrpcPort = port;
        }
        else
        {
            Status.GrpcRunning = false;
            if (!string.IsNullOrEmpty(error))
            {
                Debug.WriteLine($"[CCIC] {error}");
            }
        }
    }

    private GrpcHost? _grpcHost;

    private void RegisterUri()
    {
        // 重启通道时不要重复注册，ClassIsland 会拒绝重复的导航路径。
        if (_uriRegistered || !_settingsService.Settings.EnableUri)
        {
            return;
        }

        try
        {
            _uriNavigation.HandlePluginsNavigation(CCICProtocol.UriPathPrefix, OnUriNavigated);
            _uriRegistered = true;
        }
        catch (Exception ex)
        {
            Status.LastError = $"URI 通道注册失败：{ex.Message}";
            Debug.WriteLine($"[CCIC] URI 注册失败：{ex}");
        }
    }

    private void OnUriNavigated(ClassIsland.Core.Models.UriNavigation.UriNavigationEventArgs args)
    {
        var path = args.ChildrenPathPatterns.FirstOrDefault() ?? "";
        var query = ParseQuery(args.Uri.Query);
        var from = CCICClientIds.Normalize(GetValue(query, "from"));

        switch (path.Trim('/').ToLowerInvariant())
        {
            case "heartbeat":
            case "ping":
                _heartbeats[from] = DateTime.Now;
                Status.LastHeartbeat = $"{CCICClientIds.DisplayName(from)} · {DateTime.Now:HH:mm:ss}";
                TryReplyHeartbeat(from);
                break;

            case "notify":
                _ = HandleUriNotifyAsync(query, from);
                break;

            default:
                Debug.WriteLine($"[CCIC] 未处理的 URI 路径：{path}");
                break;
        }
    }

    private void TryReplyHeartbeat(string from)
    {
        if (!_settingsService.Settings.EnableUri)
        {
            return;
        }

        var scheme = _settingsService.Settings.LinkedClients
            .FirstOrDefault(x => string.Equals(x.Id, from, StringComparison.OrdinalIgnoreCase))?.UriScheme;
        if (string.IsNullOrWhiteSpace(scheme))
        {
            return;
        }

        var port = Status.WebSocketPort;
        var uri = $"{scheme}://ccic/ok?from=ci&transport=ws&port={port}&grpc={Status.GrpcPort}&v={CCICProtocol.Version}";
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CCIC] 心跳回执失败（{uri}）：{ex.Message}");
        }
    }

    private async Task HandleUriNotifyAsync(Dictionary<string, string> query, string from)
    {
        var content = GetValue(query, "content");
        if (string.IsNullOrWhiteSpace(content) || !_settingsService.Settings.AcceptNotifications)
        {
            return;
        }

        var request = new CCICNotificationRequest
        {
            Title = GetValue(query, "title", "昔连"),
            TitleDuration = ParseInt(GetValue(query, "titleDuration"), 5),
            Content = content,
            ContentDuration = ParseInt(GetValue(query, "contentDuration"), 20),
            Speech = GetValue(query, "speech") is "1" or "true",
            Emphasize = GetValue(query, "emphasize") is "" or "1" or "true",
            Topmost = GetValue(query, "topmost") is "1" or "true",
            Source = from
        };

        await _notificationService.NotifyAsync(request, waitForFinish: false).ConfigureAwait(false);
    }

    private async Task OnSessionOpenedAsync(WebSocketSession session)
    {
        var welcome = CCICProtocol.Welcome(_instanceId);
        await session.SendTextAsync(welcome.ToJsonString()).ConfigureAwait(false);
        UpdateSessionStatus();
    }

    private void OnSessionClosed(WebSocketSession session)
    {
        UpdateSessionStatus();
    }

    private async Task OnTextMessageAsync(WebSocketSession session, string text)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch
        {
            await session.SendTextAsync(CCICProtocol.Fail(null, "BAD_JSON", "无法解析的 JSON。").ToJsonString())
                .ConfigureAwait(false);
            return;
        }

        if (node == null)
        {
            return;
        }

        var type = CCICRouter.ReadString(node, "type") ?? "request";
        if (type == "hello")
        {
            session.ClientId = CCICClientIds.Normalize(CCICRouter.ReadString(node, "client"));
            UpdateSessionStatus();
        }
        else if (type != "request")
        {
            return;
        }

        var id = CCICRouter.ReadString(node, "id");
        var method = CCICRouter.ReadString(node, "method") ?? "";
        var parameters = node["params"];
        var clientId = session.ClientId == "unknown"
            ? CCICClientIds.Normalize(CCICRouter.ReadString(node, "client"))
            : session.ClientId;

        if (_settingsService.Settings.AllowedClients.Count > 0 &&
            !_settingsService.Settings.AllowedClients.Contains(clientId, StringComparer.OrdinalIgnoreCase))
        {
            await session.SendTextAsync(CCICProtocol.Fail(id, "CLIENT_NOT_ALLOWED", $"客户端 {clientId} 未被允许。").ToJsonString())
                .ConfigureAwait(false);
            return;
        }

        var response = await _router.HandleAsync(id, method, parameters, clientId).ConfigureAwait(false);
        if (_settingsService.Settings.VerboseProtocolLog)
        {
            Debug.WriteLine($"[CCIC] {clientId} → {method} : {response.ToJsonString()}");
        }

        await session.SendTextAsync(response.ToJsonString()).ConfigureAwait(false);
    }

    private void OnLessonStateChanged(object? sender, EventArgs e)
    {
        var payload = new JsonObject
        {
            ["state"] = _lessonQuery.GetCurrent(),
            ["time"] = DateTime.Now.ToString("HH:mm:ss")
        };
        _ = BroadcastAsync(CCICProtocol.Event("lessonStateChanged", payload).ToJsonString());
    }

    private void OnNotificationCompleted(object? sender, CCICNotificationCompletedEventArgs e)
    {
        var payload = new JsonObject
        {
            ["notificationId"] = e.NotificationId,
            ["source"] = e.Source,
            ["finishedAt"] = e.FinishedAt.ToString("HH:mm:ss")
        };
        _ = BroadcastAsync(CCICProtocol.Event("notificationFinished", payload).ToJsonString());
    }

    private async Task BroadcastAsync(string message)
    {
        try
        {
            EventRaised?.Invoke(message);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CCIC] 事件派发失败：{ex.Message}");
        }

        if (_webSocket == null)
        {
            return;
        }

        await _webSocket.BroadcastAsync(message).ConfigureAwait(false);
    }

    private void UpdateSessionStatus()
    {
        var sessions = _webSocket?.Sessions ?? [];
        Status.SessionCount = sessions.Count;
        Status.Clients = string.Join("、", sessions
            .Select(x => CCICClientIds.DisplayName(x.ClientId))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct());
    }

    /// <summary>构造状态 JSON（供 getStatus 与 UI 使用）。</summary>
    public JsonObject BuildStatusJson()
    {
        var clients = new JsonArray();
        foreach (var session in _webSocket?.Sessions ?? [])
        {
            clients.Add(new JsonObject
            {
                ["id"] = session.ClientId,
                ["name"] = CCICClientIds.DisplayName(session.ClientId),
                ["remote"] = session.RemoteAddress
            });
        }

        var heartbeats = new JsonObject();
        foreach (var (key, value) in _heartbeats)
        {
            heartbeats[key] = value.ToString("HH:mm:ss");
        }

        return new JsonObject
        {
            ["server"] = CCICProtocol.ServerName,
            ["protocol"] = CCICProtocol.Version,
            ["instanceId"] = _instanceId,
            ["websocket"] = new JsonObject
            {
                ["enabled"] = Status.WebSocketRunning,
                ["port"] = Status.WebSocketPort,
                ["sessions"] = Status.SessionCount
            },
            ["grpc"] = new JsonObject
            {
                ["enabled"] = Status.GrpcRunning,
                ["port"] = Status.GrpcPort
            },
            ["uri"] = new JsonObject
            {
                ["enabled"] = _settingsService.Settings.EnableUri && _uriRegistered
            },
            ["clients"] = clients,
            ["heartbeats"] = heartbeats,
            ["lesson"] = _lessonQuery.GetSummary() is var summary
                ? new JsonObject
                {
                    ["state"] = summary.State,
                    ["subject"] = summary.Subject,
                    ["range"] = summary.Range,
                    ["index"] = summary.LessonIndex,
                    ["count"] = summary.LessonCount
                }
                : null,
            ["notifications"] = new JsonObject
            {
                ["playing"] = _notificationService.IsPlaying,
                ["last"] = _notificationService.LastSummary
            }
        };
    }

    private void PublishEndpoint()
    {
        try
        {
            var path = EndpointFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Endpoint.Path = path;
            File.WriteAllText(path, JsonSerializer.Serialize(Endpoint, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CCIC] 写入端点公告失败：{ex.Message}");
        }
    }

    private void TryDeleteEndpointFile()
    {
        try
        {
            if (File.Exists(EndpointFilePath))
            {
                File.Delete(EndpointFilePath);
            }
        }
        catch
        {
            // ignore
        }
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query))
        {
            return result;
        }

        if (query.StartsWith('?'))
        {
            query = query[1..];
        }

        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = pair.IndexOf('=');
            if (index < 0)
            {
                result[Uri.UnescapeDataString(pair)] = "";
            }
            else
            {
                result[Uri.UnescapeDataString(pair[..index])] = Uri.UnescapeDataString(pair[(index + 1)..]);
            }
        }

        return result;
    }

    private static string GetValue(Dictionary<string, string> query, string key, string fallback = "")
    {
        return query.TryGetValue(key, out var value) ? value : fallback;
    }

    private static int ParseInt(string value, int fallback)
    {
        return int.TryParse(value, out var parsed) ? parsed : fallback;
    }
}

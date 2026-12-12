using System.Text.Json.Serialization;

namespace CyreneClassIslandConnector.Models;

/// <summary>
/// 昔连（CCIC）插件的持久化设置。
/// </summary>
public class CCICSettings
{
    /// <summary>协议版本。</summary>
    public const int ProtocolVersion = 1;

    /// <summary>是否启用 WebSocket 通道。</summary>
    public bool EnableWebSocket { get; set; } = true;

    /// <summary>WebSocket 起始端口（被占用时递增）。</summary>
    public int WebSocketPort { get; set; } = 13093;

    /// <summary>是否启用 gRPC 通道。</summary>
    public bool EnableGrpc { get; set; } = true;

    /// <summary>gRPC 起始端口（被占用时递增）。</summary>
    public int GrpcPort { get; set; } = 24093;

    /// <summary>端口被占用时的最大递增次数。</summary>
    public int PortProbeRange { get; set; } = 10;

    /// <summary>是否启用 URI 通道（classisland://plugins/ccic/*）。</summary>
    public bool EnableUri { get; set; } = true;

    /// <summary>URI 心跳的有效期（秒）。超过此时间未收到心跳则视为离线。</summary>
    public int UriHeartbeatTimeoutSeconds { get; set; } = 20;

    /// <summary>允许连接的客户端标识。空列表表示不限制。</summary>
    public List<string> AllowedClients { get; set; } = [];

    /// <summary>是否接受来自客户端的通知请求。</summary>
    public bool AcceptNotifications { get; set; } = true;

    /// <summary>是否接受来自客户端的广播触发请求。</summary>
    public bool AcceptBroadcasts { get; set; } = true;

    /// <summary>是否为客户端请求自动追加"昔连"提醒渠道的默认强调（置顶 + 提醒效果）。</summary>
    public bool EmphasizeByDefault { get; set; } = true;

    /// <summary>把协议收发记录到日志。</summary>
    public bool VerboseProtocolLog { get; set; } = false;

    /// <summary>客户端侧联动的程序（仅用于 UI 显示与 URI 回调）。</summary>
    public List<CCICLinkedClient> LinkedClients { get; set; } =
    [
        new() { Id = "cytime", DisplayName = "昔时 CyTime", UriScheme = "cytime" },
        new() { Id = "cyrenenr", DisplayName = "昔涟の随机点名器", UriScheme = "cyrenenr" }
    ];

    /// <summary>客户端侧联动的程序标识。</summary>
    public class CCICLinkedClient
    {
        public string Id { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string UriScheme { get; set; } = "";
        public bool Enabled { get; set; } = true;
    }
}

/// <summary>
/// 运行期端点信息，序列化后落盘供桌面端读取。
/// </summary>
public class CCICEndpointInfo
{
    public string Server { get; set; } = "ccic";
    public int Version { get; set; } = CCICSettings.ProtocolVersion;
    public string InstanceId { get; set; } = "";
    public int ProcessId { get; set; }
    public bool WebSocketEnabled { get; set; }
    public int WebSocketPort { get; set; }
    public bool GrpcEnabled { get; set; }
    public int GrpcPort { get; set; }
    public DateTime StartedAt { get; set; }
    public string Platform { get; set; } = "";
    [JsonIgnore] public string Path { get; set; } = "";
}

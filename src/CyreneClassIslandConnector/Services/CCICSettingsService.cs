using System.Text.Json;
using System.Text.Json.Nodes;
using CyreneClassIslandConnector.Models;

namespace CyreneClassIslandConnector.Services;

/// <summary>
/// 设置读写服务。设置文件保存在插件配置目录下的 <c>ccic.settings.json</c>。
/// </summary>
public class CCICSettingsService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly string _folder;

    /// <summary>当前设置。</summary>
    public CCICSettings Settings { get; private set; } = new();

    /// <summary>设置变更时触发。</summary>
    public event EventHandler? Changed;

    /// <summary>设置文件完整路径。</summary>
    public string SettingsPath => Path.Combine(_folder, "ccic.settings.json");

    public CCICSettingsService(string? configFolder)
    {
        _folder = string.IsNullOrWhiteSpace(configFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ClassIsland", "CyreneClassIslandConnector")
            : configFolder;
    }

    /// <summary>从磁盘加载设置。</summary>
    public void Load()
    {
        try
        {
            Directory.CreateDirectory(_folder);
            if (!File.Exists(SettingsPath))
            {
                Save();
                return;
            }

            var json = File.ReadAllText(SettingsPath);
            var loaded = JsonSerializer.Deserialize<CCICSettings>(json, SerializerOptions);
            if (loaded != null)
            {
                Settings = Normalize(loaded);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CCIC] 加载设置失败：{ex}");
        }
    }

    /// <summary>保存设置到磁盘并通知变更。</summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(Settings, SerializerOptions));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CCIC] 保存设置失败：{ex}");
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>替换设置为新对象并保存。</summary>
    public void Replace(CCICSettings settings)
    {
        Settings = Normalize(settings);
        Save();
    }

    private static CCICSettings Normalize(CCICSettings settings)
    {
        settings.WebSocketPort = ClampPort(settings.WebSocketPort, 13093);
        settings.GrpcPort = ClampPort(settings.GrpcPort, 24093);
        settings.PortProbeRange = Math.Clamp(settings.PortProbeRange, 0, 64);
        settings.UriHeartbeatTimeoutSeconds = Math.Clamp(settings.UriHeartbeatTimeoutSeconds, 5, 300);
        settings.AllowedClients ??= [];
        settings.LinkedClients ??= [];
        return settings;
    }

    private static int ClampPort(int port, int fallback)
    {
        if (port is < 1024 or > 65535)
        {
            return fallback;
        }

        return port;
    }

    /// <summary>生成一份用于诊断的 JSON 快照。</summary>
    public JsonObject ToJson() => new()
    {
        ["websocketEnabled"] = Settings.EnableWebSocket,
        ["websocketPort"] = Settings.WebSocketPort,
        ["grpcEnabled"] = Settings.EnableGrpc,
        ["grpcPort"] = Settings.GrpcPort,
        ["uriEnabled"] = Settings.EnableUri,
        ["protocolVersion"] = CCICSettings.ProtocolVersion
    };
}

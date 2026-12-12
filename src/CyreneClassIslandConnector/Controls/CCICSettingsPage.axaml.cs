using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassIsland.Shared;
using CyreneClassIslandConnector.Services;

namespace CyreneClassIslandConnector.Controls;

/// <summary>
/// 昔连设置页。
/// <para>
/// Avalonia 需要无参构造函数来激活 XAML，依赖因此通过 <see cref="IAppHost"/> 获取；
/// 若写成构造函数参数，插件加载后打开此页会报「未知错误」。
/// </para>
/// </summary>
[SettingsPageInfo("cyrene.ccic.settings", "昔连", "\ue561", "\ue561")]
public partial class CCICSettingsPage : SettingsPageBase
{
    private readonly CCICRuntime? _runtime;
    private readonly CCICSettingsService? _settingsService;
    private readonly DispatcherTimer _timer;
    private bool _loading;

    public CCICSettingsPage()
    {
        _runtime = IAppHost.TryGetService<CCICRuntime>();
        _settingsService = IAppHost.TryGetService<CCICSettingsService>();
        InitializeComponent();

        SaveButton.Click += async (_, _) => await SaveAndRestartAsync();
        RefreshButton.Click += (_, _) => RefreshStatus();
        WebsiteButton.Click += (_, _) => OpenWebsite();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => RefreshStatus();

        LoadSettings();
        RefreshStatus();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LoadSettings();
        RefreshStatus();
        _timer.Start();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void LoadSettings()
    {
        if (_settingsService == null)
        {
            return;
        }

        _loading = true;
        var settings = _settingsService.Settings;
        WebSocketToggle.IsChecked = settings.EnableWebSocket;
        WebSocketPortBox.Value = settings.WebSocketPort;
        GrpcToggle.IsChecked = settings.EnableGrpc;
        GrpcPortBox.Value = settings.GrpcPort;
        UriToggle.IsChecked = settings.EnableUri;
        AcceptNotificationsBox.IsChecked = settings.AcceptNotifications;
        AcceptBroadcastsBox.IsChecked = settings.AcceptBroadcasts;
        EmphasizeBox.IsChecked = settings.EmphasizeByDefault;
        VerboseBox.IsChecked = settings.VerboseProtocolLog;
        _loading = false;
    }

    private async Task SaveAndRestartAsync()
    {
        if (_settingsService == null || _runtime == null)
        {
            return;
        }

        var settings = _settingsService.Settings;
        settings.EnableWebSocket = WebSocketToggle.IsChecked == true;
        settings.WebSocketPort = (int)(WebSocketPortBox.Value ?? 13093);
        settings.EnableGrpc = GrpcToggle.IsChecked == true;
        settings.GrpcPort = (int)(GrpcPortBox.Value ?? 24093);
        settings.EnableUri = UriToggle.IsChecked == true;
        settings.AcceptNotifications = AcceptNotificationsBox.IsChecked == true;
        settings.AcceptBroadcasts = AcceptBroadcastsBox.IsChecked == true;
        settings.EmphasizeByDefault = EmphasizeBox.IsChecked == true;
        settings.VerboseProtocolLog = VerboseBox.IsChecked == true;
        _settingsService.Save();

        await _runtime.RestartAsync();
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        if (_loading || _runtime == null || _settingsService == null)
        {
            WebSocketStatusText.Text = "昔连运行时尚未就绪，请稍后重试。";
            return;
        }

        var status = _runtime.Status;
        WebSocketStatusText.Text = status.WebSocketRunning
            ? $"运行中 · 127.0.0.1:{status.WebSocketPort} · {status.SessionCount} 个连接"
            : "未启动";
        GrpcStatusText.Text = status.GrpcRunning
            ? $"运行中 · 127.0.0.1:{status.GrpcPort}"
            : "未启动";
        UriStatusText.Text = _settingsService.Settings.EnableUri
            ? "已监听 classisland://plugins/ccic/*"
            : "已停用";
        ClientsStatusText.Text = string.IsNullOrWhiteSpace(status.Clients) ? "无" : status.Clients;
        LessonStatusText.Text = DescribeLesson();
        ErrorText.Text = status.LastError;
        ErrorCard.IsVisible = !string.IsNullOrWhiteSpace(status.LastError);
    }

    private void OpenWebsite()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://star.cyrene.hk")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CCIC] 打开官网失败：{ex.Message}");
        }
    }

    private string DescribeLesson()
    {
        if (_runtime == null)
        {
            return "—";
        }

        var json = _runtime.BuildStatusJson();
        var lesson = json["lesson"];
        if (lesson == null)
        {
            return "—";
        }

        var state = lesson["state"]?.GetValue<string>() ?? "None";
        var subject = lesson["subject"]?.GetValue<string>() ?? "";
        var range = lesson["range"]?.GetValue<string>() ?? "";
        if (string.IsNullOrWhiteSpace(subject))
        {
            return state;
        }

        return string.IsNullOrWhiteSpace(range) ? subject : $"{subject}（{range}）";
    }
}

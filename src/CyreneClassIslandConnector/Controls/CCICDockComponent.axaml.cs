using Avalonia;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassIsland.Shared;
using CyreneClassIslandConnector.Services;

namespace CyreneClassIslandConnector.Controls;

/// <summary>
/// 昔连的 Dock 栏组件：只展示通信状态。
/// <para>
/// 课程本身 ClassIsland 已有专门的组件，这里不再重复展示，只关心「谁连上了、通不通」。
/// </para>
/// <para>
/// 注意：Avalonia 在运行时需要无参构造函数来激活 XAML，因此依赖通过 <see cref="IAppHost"/> 获取，
/// 若写成构造函数参数，插件加载后打开界面会报「未知错误」。
/// </para>
/// </summary>
[ComponentInfo("3E6C1B47-2A55-4E8D-9C1F-7B4A0D6E5F28", "昔连",
    "\ue561", "显示昔连的通信状态，以及当前连上来的 Cyrene 系列程序。")]
public partial class CCICDockComponent : ComponentBase
{
    private readonly CCICRuntime? _runtime;
    private readonly DispatcherTimer _timer;

    public CCICDockComponent()
    {
        _runtime = IAppHost.TryGetService<CCICRuntime>();
        InitializeComponent();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Refresh();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Refresh();
        _timer.Start();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void Refresh()
    {
        if (_runtime == null)
        {
            StateText.Text = "昔连运行时未就绪";
            return;
        }

        var status = _runtime.Status;
        if (!status.WebSocketRunning && !status.GrpcRunning)
        {
            StateText.Text = "通信未启动";
            ClientsText.Text = "";
            return;
        }

        var ports = new List<string>();
        if (status.WebSocketRunning)
        {
            ports.Add($"WS {status.WebSocketPort}");
        }

        if (status.GrpcRunning)
        {
            ports.Add($"gRPC {status.GrpcPort}");
        }

        StateText.Text = status.SessionCount > 0
            ? $"{status.SessionCount} 个连接 · {string.Join(" / ", ports)}"
            : $"待连接 · {string.Join(" / ", ports)}";

        ClientsText.Text = string.IsNullOrWhiteSpace(status.Clients) ? "" : status.Clients;
    }
}

namespace CyreneClassIslandConnector.Services;

/// <summary>
/// gRPC 通道宿主。
/// <para>
/// 使用 Grpc.Core（原生 HTTP/2）而不是 Grpc.AspNetCore：ClassIsland 宿主的 runtimeconfig
/// 没有声明 ASP.NET Core 共享框架，插件加载它时会失败。
/// </para>
/// </summary>
public sealed partial class GrpcHost : IDisposable
{
    private Action? _stop;

    private GrpcHost(Action stop)
    {
        _stop = stop;
    }

    /// <summary>
    /// 尝试在给定端口范围内启动 gRPC 服务。失败时返回 <c>null</c> 并给出原因。
    /// </summary>
    public static GrpcHost? TryStart(
        int startPort,
        int range,
        CCICRouter router,
        string instanceId,
        CCICRuntime runtime,
        out int port,
        out string error)
    {
        return TryStartCore(startPort, range, router, instanceId, runtime, out port, out error);
    }

    /// <summary>停止服务。</summary>
    public void Dispose()
    {
        var stop = _stop;
        _stop = null;
        stop?.Invoke();
    }
}

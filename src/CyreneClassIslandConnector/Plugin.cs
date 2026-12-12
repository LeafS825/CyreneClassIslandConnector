using ClassIsland.Core.Abstractions;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Extensions.Registry;
using CyreneClassIslandConnector.Controls;
using CyreneClassIslandConnector.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CyreneClassIslandConnector;

/// <summary>
/// 昔连（CyreneClassIslandConnector）插件入口。
/// <para>
/// 昔连是 ClassIsland 与 Cyrene 系列程序之间的数据交换枢纽：
/// 课程查询、提醒播放、广播触发，经由 URI / WebSocket / gRPC 三条通道对外提供服务。
/// </para>
/// </summary>
[PluginEntrance]
public class Plugin : PluginBase
{
    /// <inheritdoc />
    public override void Initialize(HostBuilderContext context, IServiceCollection services)
    {
        // 设置服务需要在注册前完成一次加载，后续页面与运行时共用同一实例。
        var settingsService = new CCICSettingsService(PluginConfigFolder);
        settingsService.Load();

        services.AddSingleton(settingsService);
        services.AddSingleton<CCICLessonQueryService>();
        services.AddSingleton<CCICBroadcastService>();

        // 提醒提供方必须先注册元数据，再注册宿主服务。
        services.AddNotificationProvider<CCICNotificationProvider>();
        services.AddSingleton<CCICNotificationService>();

        services.AddSingleton<CCICRuntime>();
        services.AddHostedService(provider => provider.GetRequiredService<CCICRuntime>());

        services.AddSettingsPage<CCICSettingsPage>();
        services.AddComponent<CCICDockComponent>();
    }
}

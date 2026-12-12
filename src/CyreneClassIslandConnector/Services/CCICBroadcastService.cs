using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared.Models.Automation;

namespace CyreneClassIslandConnector.Services;

/// <summary>
/// 广播服务：把客户端的 <c>broadcast</c> 请求转成 ClassIsland 的「广播信号」行动。
/// <para>
/// 由于 <c>SignalTriggerSettings</c> 定义在 ClassIsland 主程序而不是插件 SDK 中，
/// 这里通过反射构造该类型，构造失败时降级为仅回执，不影响连接。
/// </para>
/// </summary>
public class CCICBroadcastService
{
    private const string BroadcastActionId = "classisland.broadcastSignal";
    private const string SignalSettingsTypeName = "ClassIsland.Models.Automation.Triggers.SignalTriggerSettings";

    private readonly IActionService _actionService;

    public CCICBroadcastService(IActionService actionService)
    {
        _actionService = actionService;
    }

    /// <summary>触发一次广播信号。</summary>
    public async Task<bool> BroadcastAsync(string signal)
    {
        if (string.IsNullOrWhiteSpace(signal))
        {
            return false;
        }

        var settingsType = ResolveType(SignalSettingsTypeName);
        if (settingsType == null)
        {
            System.Diagnostics.Debug.WriteLine($"[CCIC] 未找到 {SignalSettingsTypeName}，广播降级。");
            return false;
        }

        try
        {
            var settings = Activator.CreateInstance(settingsType);
            settingsType.GetProperty("SignalName")?.SetValue(settings, signal);
            settingsType.GetProperty("IsRevert")?.SetValue(settings, false);

            var actionSet = new ActionSet
            {
                ActionItems = new ObservableCollection<ActionItem>
                {
                    new()
                    {
                        Id = BroadcastActionId,
                        Settings = settings
                    }
                }
            };

            await _actionService.InvokeActionSetAsync(actionSet).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CCIC] 广播信号失败：{ex}");
            return false;
        }
    }

    private static Type? ResolveType(string fullName)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                var type = assembly.GetType(fullName, throwOnError: false);
                if (type != null)
                {
                    return type;
                }
            }
            catch
            {
                // 忽略无法反射的程序集
            }
        }

        return null;
    }
}

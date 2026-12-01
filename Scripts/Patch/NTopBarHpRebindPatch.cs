using System;
using System.Reflection;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.sts2.Core.Nodes.TopBar;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 顶栏血量计数器「改绑前先解绑」（r427）。
///
/// <para><b>原版实现</b>：<c>NTopBarHp.Initialize(player)</c> 只做
/// <c>_player.Creature.CurrentHpChanged += UpdateHealth</c> 与 <c>MaxHpChanged += UpdateHealth</c>，
/// **从不先解绑**；唯一的 <c>-=</c> 在节点退出树的 <c>_Notification(1)</c> 里，而且只解绑当时那个
/// <c>_player</c>（前几位席位的处理器永远留在事件上）。</para>
///
/// <para><b>我们为什么会累积</b>：本地多控每次切前台都会走
/// <c>LocalMultiControlRuntime.RefreshTopBarForControlledPlayer</c> → <c>topBar.Hp.Initialize(player)</c>。</para>
///
/// <para><b>后果</b>：原版 <c>UpdateHealth</c> 读的是当前 <c>_player</c>，所以数字不会错，但同一次掉血
/// 会被"每切换过一次就多一份"的处理器重复处理一遍（每次都要重算文本 + <c>SetTextAutoSize</c> 自适应字号）。
/// 12 席来回切几十次后，每次掉血都在白跑几十遍；而且这些处理器再也不会被摘掉。</para>
///
/// <para><b>修法</b>：在 <c>Initialize</c> 之前把当前 <c>_player</c> 的两个事件各解绑一次
/// （一个替换一个 ⇒ 处理器数量恒为 2）。单机路径 <c>_player</c> 为空，本前缀什么都不做。</para>
/// </summary>
[HarmonyPatch(typeof(NTopBarHp), nameof(NTopBarHp.Initialize))]
internal static class NTopBarHpInitializeRebindPatch
{
    private static FieldInfo? _playerField;

    private static MethodInfo? _updateHealthMethod;

    private static bool _resolveFailed;

    private static bool _loggedOnce;

    [HarmonyPrefix]
    private static void Prefix(NTopBarHp __instance)
    {
        if (_resolveFailed)
        {
            return;
        }

        try
        {
            if (_playerField == null || _updateHealthMethod == null)
            {
                _playerField = AccessTools.Field(typeof(NTopBarHp), "_player");
                _updateHealthMethod = AccessTools.Method(typeof(NTopBarHp), "UpdateHealth");
                if (_playerField == null || _updateHealthMethod == null)
                {
                    _resolveFailed = true;
                    LocalMultiControlLogger.Warn(
                        "顶栏血量改绑补丁未生效（找不到 NTopBarHp._player / UpdateHealth）；血量处理器仍会随切人累积。");
                    return;
                }
            }

            if (_playerField.GetValue(__instance) is not Player previous)
            {
                // 首次初始化（单机 / 刚开局）：原版行为本来就是对的。
                return;
            }

            Creature? creature = previous.Creature;
            if (creature == null)
            {
                // 旧席位已经离场（立绘/生物没了）：没有事件可解绑，交给原版 Initialize。
                return;
            }

            Action<int, int> handler = (Action<int, int>)Delegate.CreateDelegate(
                typeof(Action<int, int>),
                __instance,
                _updateHealthMethod);

            creature.CurrentHpChanged -= handler;
            creature.MaxHpChanged -= handler;

            if (!_loggedOnce)
            {
                _loggedOnce = true;
                LocalMultiControlLogger.Info($"顶栏血量改绑: 已解绑旧席位的事件处理器 player={previous.NetId}（后续静默）");
            }
        }
        catch (Exception exception)
        {
            // 视觉/卫生项：失败就彻底停用，别每切一次人都抛一遍。
            _resolveFailed = true;
            LocalMultiControlLogger.Warn($"顶栏血量改绑失败（已停用该补丁）: {exception.Message}");
        }
    }
}

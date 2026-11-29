using System;
using System.Reflection;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.sts2.Core.Nodes.TopBar;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 金币计数器「改绑前先解绑」—— 修上游 v1.34 那条「gold counter animation」（r418）。
///
/// <para><b>原版实现</b>：<c>NTopBarGold.Initialize(player)</c> 只做
/// <c>_player.GoldChanged += UpdateGold</c>，**从不先解绑**；唯一的 <c>-=</c> 在节点退出树的
/// <c>_Notification(1)</c> 里，而且只解绑当前那个 <c>_player</c>。</para>
///
/// <para><b>我们为什么会踩</b>：本地多控每次切前台都会调
/// <see cref="LocalMultiControlRuntime"/> 的 <c>RefreshTopBarForControlledPlayer</c> →
/// <c>topBar.Gold.Initialize(player)</c> ⇒ 处理器逐次累积，并且**旧席位也还挂着**。</para>
///
/// <para><b>两个可见后果</b>：① 后台席位加钱时也会弹一次金币提示（但算的是当前席位的差值 = 0）；
/// ② <c>UpdateGoldAnim</c> 被同一个事件命中多次时，第二次进来会把 <c>_additionalGold</c> 清零，
/// 正在跑的那条动画的 <c>while (_additionalGold != 0)</c> 立刻退出 ⇒ 数字瞬跳、弹窗只闪一下或显示 "0"。</para>
///
/// <para><b>修法</b>：在 <c>Initialize</c> 之前把当前 <c>_player</c> 的 <c>GoldChanged</c> 解绑
/// （一个替换一个 ⇒ 处理器数量恒为 1）。单机路径 `_player` 为空，本前缀什么都不做。</para>
/// </summary>
[HarmonyPatch(typeof(NTopBarGold), nameof(NTopBarGold.Initialize))]
internal static class NTopBarGoldInitializeRebindPatch
{
    private static FieldInfo? _playerField;

    private static MethodInfo? _updateGoldMethod;

    private static bool _resolveFailed;

    private static bool _loggedOnce;

    [HarmonyPrefix]
    private static void Prefix(NTopBarGold __instance)
    {
        if (_resolveFailed)
        {
            return;
        }

        try
        {
            if (_playerField == null || _updateGoldMethod == null)
            {
                _playerField = AccessTools.Field(typeof(NTopBarGold), "_player");
                _updateGoldMethod = AccessTools.Method(typeof(NTopBarGold), "UpdateGold");
                if (_playerField == null || _updateGoldMethod == null)
                {
                    _resolveFailed = true;
                    LocalMultiControlLogger.Warn(
                        "金币计数器改绑补丁未生效（找不到 NTopBarGold._player / UpdateGold）；金币动画可能被截断。");
                    return;
                }
            }

            Player? previous = _playerField.GetValue(__instance) as Player;
            if (previous == null)
            {
                // 首次初始化（单机 / 刚开局）：原版行为本来就是对的。
                return;
            }

            Action handler = (Action)Delegate.CreateDelegate(typeof(Action), __instance, _updateGoldMethod);
            previous.GoldChanged -= handler;

            if (!_loggedOnce)
            {
                _loggedOnce = true;
                LocalMultiControlLogger.Info(
                    $"金币计数器改绑已启用（切人时先解绑旧席位, previous={previous.NetId}）");
            }
        }
        catch (Exception exception)
        {
            _resolveFailed = true;
            LocalMultiControlLogger.Warn($"金币计数器改绑失败（本次会话不再尝试）: {exception.Message}");
        }
    }
}

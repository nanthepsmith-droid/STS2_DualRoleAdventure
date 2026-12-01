using System;
using Godot;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Multiplayer.Game;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 事件自动选择的真实入口挂点：EventSynchronizer.BeginEvent 在进入事件房时为
/// 所有玩家创建各自的事件实例（内部 BeginEvent 是 fire-and-forget，选项稍后才就绪）。
/// 原先挂在 NEventRoom.RefreshEventState 上不可行——该方法仅在选项被选后
/// （StateChanged）才触发，初次进房的 SetupLayout→SetOptions 路径完全不经过它，
/// 导致后台瓦库的事件永远无人触发（表现为安全网超时切前台等人工）。
///
/// ⚠ r420（2026-11-30 实机软锁）：BeginEvent 发生在 `EventRoom.EnterInternal` **建房间之前**
/// （`NEventRoom.Create` 在同一方法里更靠后），所以 postfix 里直接开始自动选择时
/// `NEventRoom.Instance` 还是 null。后台席位没事（选项里的 UI 分支按 IsMe 跳过），
/// 但**本地那一个席位**会撞上原版选项的 `NEventRoom.Instance.SetPortrait(...)` ⇒ NRE
/// （实证：WATERFALL_OF_OBVIOUS_SECRETS 首页）。因此这里改成**延迟到本帧末尾**再扫描，
/// 让房间先建好；本地席位的房间就绪判定另有 `WakuuEventChoiceRecoveryPolicy.ShouldWaitForEventRoom` 兜底。
/// </summary>
[HarmonyPatch(typeof(EventSynchronizer), nameof(EventSynchronizer.BeginEvent))]
internal static class EventSynchronizerBeginEventPatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        // CallDeferred 在下一 idle 执行：此时 EnterInternal 已经走完 NEventRoom.Create + SetCurrentRoom。
        Callable.From(delegate
        {
            try
            {
                LocalWakuuEventAutoChoice.TryBeginPendingEvents();
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn($"扫描瓦库事件失败: {exception.Message}");
            }
        }).CallDeferred();
    }
}

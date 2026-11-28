using System;
using System.Threading.Tasks;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Runs;

namespace LocalMultiControl.Scripts.Patch;

[HarmonyPatch(typeof(PlayerChoiceSynchronizer), nameof(PlayerChoiceSynchronizer.SyncLocalChoice))]
internal static class PlayerChoiceSynchronizerPatch
{
    private struct SenderState
    {
        internal bool IsPatched;
        internal ulong? PreviousContextNetId;
        internal ulong PreviousSenderId;
    }

    [HarmonyPrefix]
    private static void Prefix(Player player, ref SenderState __state)
    {
        __state = default;
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
        {
            return;
        }

        if (RunManager.Instance.NetService is not LocalLoopbackHostGameService loopback)
        {
            return;
        }

        __state.IsPatched = true;
        // R3 B2b：钉扎前保存的"原值"读侧走唯一取数入口（逐字等价；写侧与还原照旧）。
        __state.PreviousContextNetId = LocalSeatSource.ContextSeatId();
        __state.PreviousSenderId = loopback.NetId;

        LocalContext.NetId = player.NetId;
        loopback.SetCurrentSenderId(player.NetId);
    }

    [HarmonyPostfix]
    private static void Postfix(ref SenderState __state)
    {
        RestoreSenderState(ref __state, "postfix");
    }

    [HarmonyFinalizer]
    private static Exception? Finalizer(Exception? __exception, ref SenderState __state)
    {
        RestoreSenderState(ref __state, "finalizer");
        return __exception;
    }

    private static void RestoreSenderState(ref SenderState state, string source)
    {
        if (!state.IsPatched)
        {
            return;
        }

        if (RunManager.Instance.NetService is LocalLoopbackHostGameService loopback && loopback.NetId != state.PreviousSenderId)
        {
            loopback.SetCurrentSenderId(state.PreviousSenderId);
        }

        LocalContext.NetId = state.PreviousContextNetId;
        state.IsPatched = false;
        LocalMultiControlLogger.Info($"PlayerChoice sender/context 已恢复: source={source}");
    }
}

[HarmonyPatch(typeof(GameActionPlayerChoiceContext), nameof(GameActionPlayerChoiceContext.SignalPlayerChoiceEnded))]
internal static class GameActionPlayerChoiceContextPatch
{
    [HarmonyPrefix]
    private static bool Prefix(GameActionPlayerChoiceContext __instance, ref Task __result)
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
        {
            return true;
        }

        __result = ResumeInLocalSelfCoopAsync(__instance);
        return false;
    }

    private static async Task ResumeInLocalSelfCoopAsync(GameActionPlayerChoiceContext context)
    {
        RunManager.Instance.ActionQueueSynchronizer.RequestResumeActionAfterPlayerChoice(context.Action);
        await context.Action.WaitForActionToResumeExecutingAfterPlayerChoice();
    }
}

[HarmonyPatch(typeof(HookPlayerChoiceContext), nameof(HookPlayerChoiceContext.SignalPlayerChoiceEnded))]
internal static class HookPlayerChoiceContextPatch
{
    [HarmonyPrefix]
    private static bool Prefix(HookPlayerChoiceContext __instance, ref Task __result)
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
        {
            return true;
        }

        __result = ResumeInLocalSelfCoopAsync(__instance);
        return false;
    }

    private static async Task ResumeInLocalSelfCoopAsync(HookPlayerChoiceContext context)
    {
        if (context.GameAction != null)
        {
            RunManager.Instance.ActionQueueSynchronizer.RequestResumeActionAfterPlayerChoice(context.GameAction);
            await context.GameAction.WaitForActionToResumeExecutingAfterPlayerChoice();
        }
    }
}

/// <summary>
/// 【探针】HookPlayerChoiceContext 的「本地身份」与**真实发起者**是否一致（**只记日志，不改行为**）。
///
/// <para><b>为什么需要它</b>：原版 `SignalPlayerChoiceBegun` 只有在
/// `_gameAction.OwnerId == _localPlayerId` 时才会 `RequestEnqueueHookAction`（`HookPlayerChoiceContext.cs:209`），
/// 而 `_gameAction.OwnerId` 就是发起者 `chooser`。`_localPlayerId` 由构造点的 `LocalContext.NetId` 决定，
/// 我们另有 <see cref="HookPlayerChoiceContextLocalPatch"/> 在构造后把它校正到 `Owner`。但 `Owner` 有一条
/// 兜底 `GetOwner → combatState.Players.FirstOrDefault()`（`HookPlayerChoiceContext.cs:113-117`），
/// 来源是"没有持有者的模型"（敌方 Power 等）时会落到**第一个玩家**上 ⇒ 发起者是别的本地席位时判据不成立，
/// 动作不入队、该席位回合开始会挂住（上游 v1.34 在 0.114 实机抓到的正是这类症状）。</para>
///
/// <para><b>为什么先只做探针</b>：常规场景（遗物/卡属于 B、前台是 A）我方构造后校正已经是对的，
/// 现在没有"确实命中"的证据。按"先量后猜"的规矩：先看这个锚点在实机里出不出现、出现时 `owner/source`
/// 是什么，再决定要不要照上游那样在 `SignalPlayerChoiceBegun` 把 `_localPlayerId` 直接改成 `chooser`。</para>
/// </summary>
[HarmonyPatch(typeof(HookPlayerChoiceContext), nameof(HookPlayerChoiceContext.SignalPlayerChoiceBegun))]
internal static class HookPlayerChoiceContextBegunMismatchProbePatch
{
    private static string? _lastLoggedKey;
    private static int _mismatchCount;

    [HarmonyPrefix]
    private static void Prefix(HookPlayerChoiceContext __instance, Player chooser)
    {
        try
        {
            if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
            {
                return;
            }

            if (RunManager.Instance.NetService is not LocalLoopbackHostGameService)
            {
                return;
            }

            if (chooser == null || !LocalSeatSource.IsLocalSeat(chooser.NetId))
            {
                return;
            }

            // GameAction 已生成 ⇒ 不是首次发起（后续调用只会走"暂停/恢复"，身份判据已在首次生效）。
            if (__instance.GameAction != null)
            {
                return;
            }

            ulong? localPlayerId = SynchronizerLocalPlayerId.TryRead(__instance, typeof(HookPlayerChoiceContext));
            if (localPlayerId == null || localPlayerId.Value == chooser.NetId)
            {
                return;
            }

            _mismatchCount++;
            string key = $"{localPlayerId}->{chooser.NetId}";
            if (_lastLoggedKey == key)
            {
                return;
            }

            _lastLoggedKey = key;
            LocalMultiControlLogger.Info(
                $"[探针] hook 选牌本地身份与发起者不一致（只记录、不改行为，动作可能不入队）: "
                + $"chooser={chooser.NetId}, _localPlayerId={localPlayerId}, "
                + $"owner={__instance.Owner?.NetId.ToString() ?? "null"}, "
                + $"source={__instance.Source?.GetType().Name ?? "none"}, count={_mismatchCount}");
        }
        catch (Exception exception)
        {
            // 探针出问题绝不能影响选牌本身。
            LocalMultiControlLogger.Warn($"[探针] hook 选牌身份检查失败（已忽略）: {exception.GetType().Name}: {exception.Message}");
        }
    }
}

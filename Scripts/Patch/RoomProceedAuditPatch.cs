using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 「房间推进守卫」的前置审计（2026-12-01 候选-4）：**只记录、不拦截**。
///
/// 为什么先审计：我们目前是「ready 门 + 各房独立补丁」（战斗房 / 火堆 / 商店 / 宝箱各有自己的补丁），
/// 但哪些房间真的会在"某个本地席位还没处理完"时被推进，没有实机数据。直接在 `Proceed` 上返回 false
/// 风险很高（推不动 = 卡死在房间里），所以第一步只把现场记下来：
/// <list type="bullet">
///   <item>哪个房间、当前前台是谁、本局有几个本地席位；</item>
///   <item>逐席位的状态摘要（在战斗 / 血量 / 金币），用于对齐"推进那一刻还有谁没忙完"。</item>
/// </list>
/// 下一步（有了数据再动手）：把统一判据挂到 `RunManager.Proceed` 与各房 Continue，
/// 拦下时**必须**打原因锚点（见 references「自愈/修复类闸门必须带被挡原因日志」）。
/// </summary>
[HarmonyPatch]
internal static class RoomProceedAuditPatch
{
    /// <summary>
    /// 运行时解析目标：`RunManager.Proceed` 只在 0.114 线上存在（0.111 没有这个方法）——
    /// 用声明式 attribute 会让 0.111 那侧直接编译失败，所以在运行时解析，缺了就当"这条线不需要审计"。
    /// </summary>
    private static System.Reflection.MethodBase? TargetMethod()
    {
        System.Reflection.MethodBase? method = AccessTools.Method(typeof(RunManager), "Proceed");
        if (method == null)
        {
            LocalMultiControlLogger.Info("房间推进审计：这条游戏版本没有 RunManager.Proceed，跳过（0.111 线正常现象）");
        }

        return method;
    }

    [HarmonyPrefix]
    private static void Prefix()
    {
        if (!LocalSelfCoopContext.IsEnabled)
        {
            return;
        }

        try
        {
            RunState? state = RunManager.Instance?.DebugOnlyGetState();
            string room = state?.CurrentRoom == null
                ? "null"
                : $"{state.CurrentRoom.GetType().Name}({state.CurrentRoom.RoomType})";
            ulong foreground = LocalSeatSource.ForegroundSeatId();

            StringBuilder seats = new();
            if (state != null)
            {
                IReadOnlyList<ulong> localSeats = LocalSeatSource.CurrentSeats().LocalSeatIds;
                foreach (Player player in state.Players)
                {
                    if (!localSeats.Contains(player.NetId))
                    {
                        continue;
                    }

                    if (seats.Length > 0)
                    {
                        seats.Append(", ");
                    }

                    bool inCombat = player.Creature?.CombatState != null;
                    seats.Append(player.NetId)
                        .Append(inCombat ? "(战斗中)" : "(房间内)")
                        .Append(" hp=").Append(player.Creature?.CurrentHp ?? 0)
                        .Append(" gold=").Append(player.Gold);
                }
            }

            LocalMultiControlLogger.Info(
                $"[房间推进审计] room={room}, 前台={foreground}, 本地席位=[{seats}], "
                + $"人数={state?.Players.Count ?? 0}, 局内={RunManager.Instance?.IsInProgress}");
        }
        catch (System.Exception exception)
        {
            LocalMultiControlLogger.Warn($"房间推进审计记录失败（不影响推进）: {exception.Message}");
        }
    }
}

using System;
using System.Linq;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Saves;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 0.115 新增的 <c>AscensionHelper.GetDreadStreak(SerializableRun)</c> 会按
/// <c>PlatformUtil.GetLocalPlayerId(run.PlatformType)</c> 去存档里找"平台本地玩家"，找不到就抛
/// <c>InvalidOperationException("Local player not found in serializable run.")</c>。
///
/// <para><b>本地多控为什么必踩</b>：我们的席位 NetId 是回环里伪造的一串 id，未必等于 Steam 账号 id
/// ⇒ 从主菜单「放弃多人局」时，<c>NMultiplayerSubmenu.TryAbandonMultiplayerRun</c> 里这一句抛异常，
/// 被外层 catch 吞成 <c>[ERROR] Failed to upload run history/metrics</c>，**同一 try 里的
/// <c>UpdateProgressWithRunData</c> 与 <c>CreateRunHistoryEntry</c> 因此都没跑**（这局不进历史、
/// 不计败场）。实机 0.115 首局日志里出现 3 次。</para>
///
/// 修法：只在"本地多控 + 存档里确实没有平台本地玩家"时短路，把 Dread 连胜按 0 记；
/// 官方联机路径原样放行（该玩家一定在存档里，prefix 会 `return true`）。
/// </summary>
[HarmonyPatch(typeof(AscensionHelper), nameof(AscensionHelper.GetDreadStreak), new[] { typeof(SerializableRun) })]
internal static class AscensionHelperDreadStreakGuardPatch
{
    [HarmonyPrefix]
    private static bool Prefix(SerializableRun run, ref int __result)
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
        {
            return true;
        }

        try
        {
            ulong localPlayerId = PlatformUtil.GetLocalPlayerId(run.PlatformType);
            if (run.Players.Any((p) => p.NetId == localPlayerId))
            {
                return true;
            }
        }
        catch (Exception)
        {
            // 平台层取不到 id 也按"找不到"处理（本地多控下没有意义）。
        }

        LocalMultiControlLogger.Info(
            "[退局] 本地多控：存档里没有平台本地玩家，Dread 连胜按 0 记（原版此处会抛，导致这局不进历史）");
        __result = 0;
        return false;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 0.115 新增的 <c>AscensionHelper.GetDreadStreak(SerializableRun)</c> 会按
/// <c>PlatformUtil.GetLocalPlayerId(run.PlatformType)</c> 去存档里找"平台本地玩家"，找不到就抛
/// <c>InvalidOperationException("Local player not found in serializable run.")</c>。
///
/// <para><b>本地多控为什么必踩</b>：回环 host 服务把网络平台报成 <c>PlatformType.None</c>
/// （该平台策略的占位本地玩家 id 恒为 <b>1</b>），而 run 里的席位是本机 Steam ID
/// （76561198…）⇒ <b>必然</b>找不到人。从主菜单「放弃多人局」时，
/// <c>NMultiplayerSubmenu.TryAbandonMultiplayerRun</c> 里这一句抛异常，被外层 catch 吞成
/// <c>[ERROR] Failed to upload run history/metrics</c>，**同一 try 里的
/// <c>UpdateProgressWithRunData</c> 与 <c>CreateRunHistoryEntry</c> 因此都没跑**（这局不进历史、
/// 不计败场）。</para>
///
/// <para><b>r462 订正（2026-12-11 实机）</b>：首版把「本地多控会话已启用」当闸门 ⇒ 实测**失效**。
/// 主菜单点「放弃」时，进局那次 <c>RunManager.CleanUp</c> 已经把会话关掉
/// （日志 <c>本地多控模式已关闭，原因: RunManager.CleanUp</c>）⇒ 闸门直接放行回原版抛异常，
/// <c>[退局]</c> 锚点一条都没有。现在判据**与会话状态无关**：只看「按存档自己记的平台认不到本地玩家」
/// 这一件客观事实（复用 <see cref="RunProgressLocalPlayerPolicy"/>，与整局进度写入的校正同一口径）。</para>
///
/// 修法：认不到时先按 <c>PlatformUtil.PrimaryPlatform</c>（Steam）找席位，找到就照常算 Dread 连胜；
/// 两个平台都认不到才按 0 记。官方联机路径（存档里就有平台本地玩家）原样放行。
/// </summary>
[HarmonyPatch(typeof(AscensionHelper), nameof(AscensionHelper.GetDreadStreak), new[] { typeof(SerializableRun) })]
internal static class AscensionHelperDreadStreakGuardPatch
{
    [HarmonyPrefix]
    private static bool Prefix(SerializableRun run, ref int __result)
    {
        try
        {
            List<SerializablePlayer>? players = run?.Players;
            if (players == null || players.Count <= 1)
            {
                // 单人局原版不查平台（直接取 1 号占位 id），无需介入。
                return true;
            }

            PlatformType original = run!.PlatformType;
            ulong localId = PlatformUtil.GetLocalPlayerId(original);
            PlatformType primary = PlatformUtil.PrimaryPlatform;
            bool hasAlternative = primary != original;
            ulong primaryId = hasAlternative ? PlatformUtil.GetLocalPlayerId(primary) : 0UL;

            RunProgressLocalPlayerPolicy.Action action = RunProgressLocalPlayerPolicy.Decide(
                players.Select(player => player.NetId).ToList(),
                localId,
                hasAlternative,
                primaryId,
                out ulong resolvedNetId);

            if (action == RunProgressLocalPlayerPolicy.Action.Keep)
            {
                return true;
            }

            if (action == RunProgressLocalPlayerPolicy.Action.Rewrite)
            {
                SerializablePlayer? localPlayer = players.FirstOrDefault(player => player.NetId == resolvedNetId);
                if (localPlayer?.CharacterId is ModelId characterId)
                {
                    __result = AscensionHelper.GetDreadStreak(
                        ModelDb.GetById<CharacterModel>(characterId),
                        players.Count > 1,
                        localPlayer!.ExtraFields.IsPlayingRotatingCharacter);
                    LocalMultiControlLogger.Info(
                        "[退局] 本地多控：存档平台认不到本地玩家，改用主平台席位算 Dread 连胜"
                        + $"（platform={original} -> {primary}, netId={resolvedNetId}, streak={__result}）；"
                        + "原版此处会抛，导致这局不进历史");
                    return false;
                }
            }

            __result = 0;
            LocalMultiControlLogger.Warn(
                "[退局] 本地多控：存档里认不到平台本地玩家，Dread 连胜按 0 记"
                + $"（platform={original}, netId={localId}, players={DescribePlayers(players)}）；"
                + "原版此处会抛，会导致这局不进历史");
            return false;
        }
        catch (Exception exception)
        {
            // 兜不住就交回原版（行为与本轮修复前一致），至少不吞掉原版异常。
            LocalMultiControlLogger.Warn($"[退局] Dread 连胜守卫异常，交回原版: {exception.Message}");
            return true;
        }
    }

    private static string DescribePlayers(IReadOnlyList<SerializablePlayer> players)
    {
        return string.Join(",", players.Select(player => $"{player.NetId}:{player.CharacterId?.Entry ?? "none"}"));
    }
}

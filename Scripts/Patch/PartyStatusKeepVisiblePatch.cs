using System;
using Godot;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes.Combat;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 别让「悬停结束」把条件常显的血条淡出（r410）。
///
/// <para>原版 <c>NCreature.OnUnfocus</c> 对非本地玩家的立绘血条调 <c>AnimateOut()</c>；
/// 我们把它钉住后，如果真人在该席位上来回悬停，条就会在每次移开时消失 ⇒ 用前缀拦掉
/// "条件仍然成立的那一次淡出"，交给 <see cref="LocalCombatVisualCompanionNode"/> 统一管。</para>
///
/// <para>只对**玩家**生物生效（怪物/敌人的条不归我们管），死亡一律放行（交给死亡动画）。</para>
/// </summary>
[HarmonyPatch(typeof(NCreatureStateDisplay), nameof(NCreatureStateDisplay.AnimateOut))]
internal static class PartyStatusKeepVisiblePatch
{
    [HarmonyPrefix]
    private static bool Prefix(NCreatureStateDisplay __instance)
    {
        try
        {
            if (!LocalWakuuAutopilotConfig.AlwaysShowPartyStatus || !LocalSelfCoopContext.IsEnabled)
            {
                return true;
            }

            Creature? creature = LocalCombatVisualCompanionNode.ResolveOwnerCreature(__instance);
            Player? player = creature?.Player;
            if (player == null || LocalSelfCoopContext.IsTemporarySeat(player.NetId))
            {
                return true;
            }

            bool keep = PartyStatusVisibilityPolicy.ShouldShow(
                enabled: true,
                isAlive: creature!.IsAlive,
                currentHp: creature.CurrentHp,
                maxHp: creature.MaxHp,
                block: creature.Block);

            return !keep;
        }
        catch
        {
            // 视觉项：任何异常都不拦原版行为。
            return true;
        }
    }
}

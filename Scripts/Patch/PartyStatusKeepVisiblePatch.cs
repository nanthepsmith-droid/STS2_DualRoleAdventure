using System;
using Godot;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Nodes.Combat;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 「条件常显血条」归属判定的唯一入口（r410 起；r418 扩到宠物；r427 抽出供两条补丁共用）。
///
/// <para>只对**本地席位的玩家本体与其宠物**为真（怪物/敌人不归我们管），
/// 死亡、临时席位（战神）一律为假（交给死亡动画 / 它们自己的血条）。</para>
/// </summary>
internal static class PartyBarKeepVisibleLogic
{
    /// <summary>这条状态条此刻是否应该被我们钉住（开关开 + 归属是本地席位 + 不满血或有格挡）。</summary>
    internal static bool IsKeptVisible(NCreatureStateDisplay display)
    {
        if (!LocalWakuuAutopilotConfig.AlwaysShowPartyStatus || !LocalSelfCoopContext.IsEnabled)
        {
            return false;
        }

        Creature? creature = LocalCombatVisualCompanionNode.ResolveOwnerCreature(display);
        if (creature == null)
        {
            return false;
        }

        // 玩家本体直接归我们管；宠物（Osty 等）只在「主人是本地席位且不是战神」时归我们管
        // —— 原版对这两种情况都会在悬停结束时淡出（`_isRemotePlayerOrPet`）。
        bool isPlayerBody = creature.Player != null;
        Player? owner = creature.Player ?? creature.PetOwner;
        if (owner == null || LocalSelfCoopContext.IsTemporarySeat(owner.NetId))
        {
            return false;
        }

        return isPlayerBody
            ? PartyStatusVisibilityPolicy.ShouldShow(
                enabled: true,
                isAlive: creature.IsAlive,
                currentHp: creature.CurrentHp,
                maxHp: creature.MaxHp,
                block: creature.Block)
            : PartyStatusVisibilityPolicy.ShouldShowPetStatus(
                enabled: true,
                isAlive: creature.IsAlive,
                ownerIsLocalSeat: LocalSelfCoopContext.IsLocalSessionSeat(owner.NetId),
                ownerIsTemporarySeat: false,
                currentHp: creature.CurrentHp,
                maxHp: creature.MaxHp,
                block: creature.Block);
    }
}

/// <summary>
/// 别让「悬停结束」把条件常显的血条淡出（r410；r418 扩到宠物）。
///
/// <para>原版 <c>NCreature.OnUnfocus</c> 对非本地玩家的立绘血条调 <c>AnimateOut()</c>；
/// 我们把它钉住后，如果真人在该席位上来回悬停，条就会在每次移开时消失 ⇒ 用前缀拦掉
/// "条件仍然成立的那一次淡出"，交给 <see cref="LocalCombatVisualCompanionNode"/> 统一管。</para>
///
/// <para>只对**本地席位的玩家本体与其宠物**生效（怪物/敌人的条不归我们管），
/// 死亡、临时席位（战神）一律放行（交给死亡动画 / 它们自己的血条）。</para>
/// </summary>
[HarmonyPatch(typeof(NCreatureStateDisplay), nameof(NCreatureStateDisplay.AnimateOut))]
internal static class PartyStatusKeepVisiblePatch
{
    [HarmonyPrefix]
    private static bool Prefix(NCreatureStateDisplay __instance)
    {
        try
        {
            return !PartyBarKeepVisibleLogic.IsKeptVisible(__instance);
        }
        catch
        {
            // 视觉项：任何异常都不拦原版行为。
            return true;
        }
    }
}

/// <summary>
/// 别让「悬停进来」把已经整条亮着的血条重播一遍淡入（r427）。
///
/// <para>原版 <c>NCreature.OnFocus</c> 对非本地玩家的立绘血条是**无条件**调
/// <c>AnimateIn(HealthBarAnimMode.FromHidden)</c>，而 <c>AnimateIn</c> 的第一步就是把
/// <c>Modulate.A</c> 归零、再把位置推回去、最后花 0.15s 淡回来。上一支前缀已经把"移开时的淡出"
/// 拦掉了 ⇒ 真人在后台席位的立绘上划过时，条就是「亮着 → 瞬间消失 → 0.15s 淡回」，看起来像闪一下。</para>
///
/// <para>判据只认两种情况同时成立：① 模式是 <c>FromHidden</c>（战斗开始 / 召唤那种入场动画不放行会误伤）；
/// ② 这条此刻**已经整条可见**（<c>Visible</c> 且 alpha ≥ 0.99）。真的从隐藏态淡入时照旧放行 ——
/// 包括 <see cref="LocalCombatVisualCompanionNode"/> 自己的补显路径（那条只在不可见/半透明时才调）。</para>
/// </summary>
[HarmonyPatch(typeof(NCreatureStateDisplay), nameof(NCreatureStateDisplay.AnimateIn))]
internal static class PartyStatusKeepVisibleAnimateInPatch
{
    /// <summary>只记第一条锚点：这是悬停热路径，逐次打日志会把日志刷满。</summary>
    private static bool _loggedOnce;

    [HarmonyPrefix]
    private static bool Prefix(NCreatureStateDisplay __instance, HealthBarAnimMode mode)
    {
        try
        {
            // 先筛掉「不需要看归属」的廉价条件：别让每次悬停都去走一遍父节点解析。
            bool fromHidden = mode == HealthBarAnimMode.FromHidden;
            bool visible = __instance.Visible;
            float alpha = __instance.Modulate.A;
            if (!fromHidden || !visible || alpha < 0.99f)
            {
                return true;
            }

            if (!PartyStatusVisibilityPolicy.ShouldSkipReplayAnimateIn(
                    fromHidden,
                    visible,
                    alpha,
                    PartyBarKeepVisibleLogic.IsKeptVisible(__instance)))
            {
                return true;
            }

            if (!_loggedOnce)
            {
                _loggedOnce = true;
                LocalMultiControlLogger.Info("队友血条常显: 跳过重播淡入（条已整条可见，后续静默）");
            }

            return false;
        }
        catch
        {
            return true;
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 敌人"打上去等于白打"的判据（2026-11-30 实机后新增；r421 补上托管口径一致性）。
///
/// 两个来源（都在原版里把血条画成紫色）：
/// 1. <c>HpDisplay.InfiniteWithNumbers</c>：`HardenedShellPower` 的护壳本回合已被打空
///    （例如精英 `SkulkingColony`），本回合剩余伤害全部被压成 0 —— 视觉上血条变紫、数字还在；
/// 2. <c>HpDisplay.InfiniteWithoutNumbers</c>：`WaterfallGiant` 进入 ABOUT_TO_BLOW 后把 HP 设成
///    999999999 并显示 ∞ —— 这场的设计是"撑到它自爆"，不该把输出浪费在它身上。
///
/// 两条都只在**本回合**成立；护壳在 `BeforeSideTurnStart` 复位，所以判据必须现读，不能缓存。
///
/// ⚠ r422（2026-11-30 实机死锁教训）："能不能打"这个判据必须**同时**喂给
/// ① 大脑（选牌）② <c>LocalWakuuRelicRuntime.HasHostedPlayableCards</c>（收口/结束回合门）。
/// 只改大脑会让"大脑不出牌"与"托管口径有牌可打"打架 ⇒ 回合永远收不了、看门狗无限空转
/// （实机：SkulkingColony 护壳打空后 round 4 空转 85 次、`cardsPlayed=0`）。
/// 所以本文件提供 <see cref="ShouldSkipHostedAttack"/> 作为**唯一口径**，两边都调它。
/// </summary>
internal static class WakuuEnemyTargeting
{
    /// <summary>该敌人是否处于"无限血 / 护壳已耗尽"的免伤显示状态。</summary>
    internal static bool IsDamageImmune(Creature creature)
    {
        try
        {
            return creature.HpDisplay.IsInfinite();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>该敌人是否处于【无实体】（受到的伤害压成 1）。</summary>
    internal static bool IsIntangible(Creature creature)
    {
        try
        {
            return creature.GetPowerAmount<IntangiblePower>() > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 对它打出攻击牌是否"基本等于白打"（无实体 → 每段 1 点；免伤显示 → 本回合 0 点）。
    /// 只用于**攻击牌**的取值与选目标；对需要指向敌人的技能（上虚弱/易伤）不适用。
    /// </summary>
    internal static bool IsAttackWasted(Creature creature)
    {
        return IsDamageImmune(creature) || IsIntangible(creature);
    }

    /// <summary>所有可打击敌人是否都免疫伤害（无限血 / 护壳耗尽）。空场返回 false。</summary>
    internal static bool AreAllHittableEnemiesDamageImmune(ICombatState? combatState)
    {
        if (combatState == null)
        {
            return false;
        }

        try
        {
            bool any = false;
            foreach (Creature? enemy in combatState.HittableEnemies)
            {
                if (enemy == null || !enemy.IsAlive)
                {
                    continue;
                }

                any = true;
                if (!IsDamageImmune(enemy))
                {
                    return false;
                }
            }

            return any;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 这张攻击牌是否**只有伤害、没有任何附加效果**（r423，用户 2026-11-30 口径）。
    ///
    /// 判定只看 `DynamicVars` 的键：伤害类键（Damage / Repeat / 计算型伤害 / 自伤）以外的键
    /// （Cards=抽牌、Energy、Heal、状态类 PowerVar、Gold/Forge/Stars/Summon…）都算"有效果"；
    /// 另外**带格挡**（`GainsBlock`，如铁斩波）也算有效果。
    ///
    /// 三个保守边界：
    /// ① 一个可读变量都没有（脚本型/计算型伤害）⇒ **不判纯伤害**（宁可打出去，也别把有效果的牌当纯伤害）；
    /// ② 读取抛异常 ⇒ 同样不判纯伤害；
    /// ③ 非攻击牌恒 false（技能/能力不参与这条判据）。
    ///
    /// ⚠ 已知局限：效果完全写在 `OnPlay` 里、既不进 `DynamicVars` 也不带格挡的攻击牌会被误判为"纯伤害"。
    /// 这类牌在免伤敌人面前会被压到极低分；遇到就把卡名记下来，补一个显式例外。
    /// </summary>
    internal static bool IsPureDamageAttack(CardModel? card)
    {
        if (card == null || card.Type != CardType.Attack)
        {
            return false;
        }

        if (card.GainsBlock)
        {
            return false;
        }

        bool sawAnyVar = false;
        try
        {
            foreach (KeyValuePair<string, DynamicVar> pair in card.DynamicVars)
            {
                sawAnyVar = true;
                if (!IsDamageOnlyVarKey(pair.Key))
                {
                    return false;
                }
            }
        }
        catch
        {
            return false;
        }

        return sawAnyVar;
    }

    /// <summary>伤害类 DynamicVar 的键（不含任何"给敌人上状态 / 抽牌 / 加资源"的键）。</summary>
    private static bool IsDamageOnlyVarKey(string key)
    {
        switch (key)
        {
            case "Damage":
            case "Repeat":
            case "DamagePerTurn":
            case "CalculatedDamage":
            case "CalculationBase":
            case "CalculationExtra":
            case "ExtraDamage":
            case "OstyDamage":
            case "HpLoss":
                return true;
            default:
                return false;
        }
    }

    /// <summary>按该席位当前战斗状态判断这张攻击牌是否该跳过（自带全场免疫判定）。</summary>
    internal static bool ShouldSkipHostedAttack(Player player, CardModel card)
    {
        return ShouldSkipHostedAttack(player, card, AreAllHittableEnemiesDamageImmune(player.Creature?.CombatState));
    }

    /// <summary>
    /// 托管口径：敌方全部免疫伤害时，**纯伤害攻击**不算可出牌（打上去 0 伤害、0 效果）。
    ///
    /// r423（用户口径）：**带特效的攻击照常打**（抽牌 / 上易伤虚弱 / 加格挡…效果不受"伤害为 0"影响），
    /// 它们只在评分上降一部分，不参与"跳过"。这样也不会再出现"手里明明有抽牌攻击却收口"的怪事。
    ///
    /// ⚠ 大脑（选牌）与 <c>HasHostedPlayableCards</c>（收口/结束回合门）**必须共用**这个判据，
    /// 否则会出现"大脑不出牌、收口认为还有牌"的死锁（r422 实机：85 次空转）。
    /// </summary>
    internal static bool ShouldSkipHostedAttack(Player player, CardModel card, bool allHittableEnemiesDamageImmune)
    {
        if (!allHittableEnemiesDamageImmune)
        {
            return false;
        }

        return IsPureDamageAttack(card);
    }
}

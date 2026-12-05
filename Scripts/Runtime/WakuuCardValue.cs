using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models.Powers;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 瓦库出牌的**共享取数层**（2026-12-01）：卡面伤害/格挡粗估、格挡翻倍、斩杀特效牌、能量保留遗物。
///
/// 为什么单独一个文件：这些判据必须被**两处同时使用** ——
/// ① <c>ScoredWakuuBrain</c>（选哪张牌）；② <c>LocalWakuuRelicRuntime.HasHostedPlayableCards</c>（这一席还有没有活干）。
/// r422 的 85 次空转就是"只改大脑、收口判据没跟上"造成的；取值口径分成两份迟早还会再撞一次。
/// </summary>
internal static class WakuuCardValue
{
    /// <summary>冰淇淋：多余能量留到下一回合。</summary>
    private const string IceCreamRelic = "ICE_CREAM";

    /// <summary>佩尔之泪：带着未花费能量结束回合 ⇒ 下回合 +2。</summary>
    private const string PaelsTearsRelic = "PAELS_TEARS";

    /// <summary>佩尔的士兵：一张牌的格挡翻倍，随后休眠 2 回合（`Status == Active` = 可用）。</summary>
    private const string PaelsLegionRelic = "PAELS_LEGION";

    /// <summary>护腕：每场战斗第一张格挡牌翻倍（用掉后 `Status` 变 Normal）。</summary>
    private const string VambraceRelic = "VAMBRACE";

    /// <summary>原版三张"斩杀时有额外收益"的牌（用户 2026-12-01 点名）。</summary>
    private static readonly HashSet<string> KnownKillBonusCards = new(StringComparer.Ordinal)
    {
        "FEED",          // 狂宴：斩杀 +3 最大生命
        "THE_HUNT",      // 狩猎：斩杀额外一次卡牌奖励
        "HAND_OF_GREED", // 贪婪之手：斩杀 +20 金币
    };

    /// <summary>"这张牌斩杀时有额外收益"的缓存（键 = 卡牌 entry，避免每张牌每次决策都查本地化）。</summary>
    private static readonly Dictionary<string, bool> _killBonusCache = new(StringComparer.Ordinal);

    // ------------------------------------------------------------------
    // 卡面估值（与评分大脑同一份实现）
    // ------------------------------------------------------------------

    /// <summary>
    /// 对单个目标的粗估伤害 = (卡面伤害含附魔 + 力量) × 段数。
    /// ⚠ 一律走 <see cref="WakuuCardVarReader"/>：`DynamicVars.Damage` / `.Repeat` 是硬转型访问器，
    /// 第三方卡把同名变量声明成别的类型就会抛（猪猪 mod `PIG_MULTI_SHOT` 的 Repeat，见 BUG-30）。
    /// </summary>
    internal static int EstimateDamage(CardModel card, Player owner, bool enemiesIntangible)
    {
        if (!WakuuCardVarReader.TryReadEnchantedInt(card, "Damage", out int perHit))
        {
            return 0;
        }

        int hits = WakuuVarMath.RepeatOrDefault(
            WakuuCardVarReader.TryReadInt(card, "Repeat", out int repeat),
            repeat);

        if (enemiesIntangible)
        {
            return Math.Max(0, hits);
        }

        int strength = owner.Creature.GetPowerAmount<StrengthPower>();
        return WakuuVarMath.EstimateAttackDamage(perHit, strength, hits);
    }

    /// <summary>粗估格挡 = 卡面格挡（含附魔）+ 敏捷。</summary>
    internal static int EstimateBlock(CardModel card, Player owner)
    {
        if (!WakuuCardVarReader.TryReadEnchantedInt(card, "Block", out int baseBlock))
        {
            return 0;
        }

        int dexterity = owner.Creature.GetPowerAmount<DexterityPower>();
        return WakuuVarMath.EstimateBlockGain(baseBlock, dexterity);
    }

    // ------------------------------------------------------------------
    // 格挡翻倍（用户口径：有翻倍效果时优先选"格挡更多"的牌，别浪费）
    // ------------------------------------------------------------------

    /// <summary>
    /// 该玩家此刻打出一张格挡牌时，格挡会不会被翻倍。四处来源（都是原版的"格挡翻倍"）：
    /// 佩尔的士兵（非休眠）/ 护腕（本场第一张）/ 【不动】Power / 影子融合 Power。
    /// 判据只影响**排序**（谁格挡更多就更值得打），不改变任何实际结算。
    /// </summary>
    internal static bool IsBlockAmplified(Player owner)
    {
        try
        {
            foreach (RelicModel relic in owner.Relics)
            {
                string? entry = relic?.Id.Entry;
                if (entry == null)
                {
                    continue;
                }

                if (entry == PaelsLegionRelic && relic!.Status == RelicStatus.Active)
                {
                    return true;
                }

                if (entry == VambraceRelic && relic!.Status == RelicStatus.Active)
                {
                    return true;
                }
            }

            Creature creature = owner.Creature;
            return creature.GetPowerAmount<UnmovablePower>() > 0
                || creature.GetPowerAmount<ShadowmeldPower>() > 0;
        }
        catch
        {
            // 第三方遗物/能力读取出问题 ⇒ 按"没有翻倍"处理（不让排序判据把出牌链带崩）。
            return false;
        }
    }

    // ------------------------------------------------------------------
    // 斩杀特效牌（狂宴 / 狩猎 / 贪婪之手 + 描述里带"斩杀"的第三方卡）
    // ------------------------------------------------------------------

    /// <summary>
    /// 这张牌是不是"只会给格挡"的技能牌（没有伤害/抽牌/上状态等附带效果）。
    /// 用于"冰淇淋 + 敌人这回合不打人"时判断格挡牌是不是纯浪费。
    /// 判据：技能牌 + 有格挡 + DynamicVars 里只有格挡类键（第三方卡变量读不出来时**不**判纯格挡，
    /// 宁可照常打，也不要把有用的牌留住）。
    /// </summary>
    internal static bool IsPureBlockSkill(CardModel card)
    {
        if (card.Type != CardType.Skill || !card.GainsBlock)
        {
            return false;
        }

        bool sawAny = false;
        try
        {
            foreach (KeyValuePair<string, DynamicVar> pair in card.DynamicVars)
            {
                sawAny = true;
                if (pair.Key is not ("Block" or "BlockPerTurn"))
                {
                    return false;
                }
            }
        }
        catch
        {
            return false;
        }

        return sawAny;
    }

    /// <summary>这张牌在斩杀敌人时是否有额外收益（加最大生命 / 加金币 / 额外卡牌奖励）。</summary>
    internal static bool HasKillBonus(CardModel card)
    {
        try
        {
            string entry = card.Id.Entry;
            if (KnownKillBonusCards.Contains(entry))
            {
                return true;
            }

            if (_killBonusCache.TryGetValue(entry, out bool cached))
            {
                return cached;
            }

            // 兜底：看卡面文本里有没有"斩杀"（用户口径：认不出机制就退化成认这三张原版牌；
            // 这里再宽一档，第三方卡只要本地化文本用同一个词也能命中）。
            // ⚠ 必须读**原始**文本（GetRawText）：GetFormattedText 会走 SmartFormat，
            // 卡面里的 {Damage:diff()} / {Energy:energyIcons()} 在此时机拿不到扩展 ⇒ 游戏打
            // ERROR 级 `Localization formatting error!` 再返回原文（待查-18，r435~r436 每局 7~35 条）。
            bool detected = false;
            try
            {
                string text = card.Description?.GetRawText() ?? string.Empty;
                detected = WakuuCardTextPolicy.ContainsKillBonus(text);
            }
            catch
            {
                // 本地化缺键（GetRawText 抛 LocException）/ 第三方自定义 LocString：按"没有斩杀收益"处理。
            }

            _killBonusCache[entry] = detected;
            if (detected)
            {
                // 验收锚点（r445）：确认这一档走的是"读原始文本"兜底，而不是上面的白名单。
                // 每个 entry 只打一次（缓存已落），日志里 N 条 = 认出了 N 张不同的牌。
                LocalMultiControlLogger.Info($"[瓦库托管] 斩杀收益按卡面文本命中：{entry}");
            }

            return detected;
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------------
    // 能量保留（冰淇淋 / 佩尔之泪）
    // ------------------------------------------------------------------

    /// <summary>该玩家身上有哪些"按剩余能量结算"的效果。只在评分大脑档生效（默认启发式零变化）。</summary>
    internal static WakuuEnergyRetention DescribeRetention(Player owner)
    {
        if (!string.Equals(
                LocalWakuuAutopilotConfig.BrainMode,
                LocalWakuuAutopilotConfig.ScoredBrainMode,
                StringComparison.Ordinal))
        {
            // 启发式档没有"值不值得"的判断能力，硬套保留规则只会让它少打牌 ⇒ 整条链路只在 scored 档生效。
            return WakuuEnergyRetention.None;
        }

        WakuuEnergyRetention retention = WakuuEnergyRetention.None;
        try
        {
            foreach (RelicModel relic in owner.Relics)
            {
                string? entry = relic?.Id.Entry;
                if (entry == IceCreamRelic)
                {
                    retention |= WakuuEnergyRetention.CarriesOver;
                }
                else if (entry == PaelsTearsRelic)
                {
                    retention |= WakuuEnergyRetention.LeftoverBonus;
                }
            }
        }
        catch
        {
            return WakuuEnergyRetention.None;
        }

        return retention;
    }

    /// <summary>构造"要不要留能量"的现场快照（来袭伤害 / 我方血量 / 最薄血敌人）。</summary>
    internal static WakuuHoldSituation DescribeHoldSituation(Player owner, ICombatState? combatState)
    {
        WakuuEnergyRetention retention = DescribeRetention(owner);
        if (retention == WakuuEnergyRetention.None || combatState == null)
        {
            return default;
        }

        int incoming = LocalWakuuThreatEstimate.EstimateIncomingDamage(combatState);
        int weakest = -1;
        bool any = false;
        try
        {
            foreach (Creature? enemy in combatState.HittableEnemies)
            {
                if (enemy == null || !enemy.IsAlive || WakuuEnemyTargeting.IsDamageImmune(enemy))
                {
                    continue;
                }

                any = true;
                int effective = Math.Max(0, enemy.CurrentHp - enemy.Block);
                if (weakest < 0 || effective < weakest)
                {
                    weakest = effective;
                }
            }
        }
        catch
        {
            any = false;
        }

        Creature self = owner.Creature;
        return new WakuuHoldSituation(
            retention,
            owner.PlayerCombatState?.Energy ?? 0,
            incoming,
            self.CurrentHp,
            self.Block,
            any ? weakest : -1);
    }

    /// <summary>把一张牌映射成保留判据需要的标量（伤害/格挡与评分大脑同一份估值）。</summary>
    internal static WakuuHoldCard DescribeHoldCard(CardModel card, Player owner, WakuuEnergyRetention retention)
    {
        if (retention == WakuuEnergyRetention.None)
        {
            return default;
        }

        bool isAttack = card.Type == CardType.Attack;
        bool gainsBlock = card.GainsBlock;
        int damage = isAttack ? EstimateDamage(card, owner, enemiesIntangible: false) : 0;
        int block = gainsBlock ? EstimateBlock(card, owner) : 0;
        return new WakuuHoldCard(
            card.EnergyCost.GetAmountToSpend(),
            card.EnergyCost.CostsX,
            isAttack,
            damage,
            gainsBlock,
            block,
            isPureBlockOnly: IsPureBlockSkill(card));
    }

    /// <summary>这张牌是否应当留着不打（供大脑过滤 + 收口判据共用）。</summary>
    internal static bool ShouldHold(
        in WakuuHoldSituation situation,
        in WakuuHoldCard card,
        out string reason)
    {
        return WakuuEnergyHoldPolicy.ShouldHold(in situation, in card, out reason);
    }
}

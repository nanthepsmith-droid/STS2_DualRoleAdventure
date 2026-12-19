using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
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

    /// <summary>钢笔尖：每第 10 张攻击牌双倍伤害（蓄满时 `Status == Active`）。</summary>
    private const string PenNibRelic = "PEN_NIB";

    /// <summary>X 化合物：X 费牌的效果数值 +2（`ChemicalX.ModifyXValue`）。</summary>
    private const string ChemicalXRelic = "CHEMICAL_X";

    /// <summary>原版三张"斩杀时有额外收益"的牌（用户 2026-12-01 点名）。</summary>
    private static readonly HashSet<string> KnownKillBonusCards = new(StringComparer.Ordinal)
    {
        "FEED",          // 狂宴：斩杀 +3 最大生命
        "THE_HUNT",      // 狩猎：斩杀额外一次卡牌奖励
        "HAND_OF_GREED", // 贪婪之手：斩杀 +20 金币
    };

    /// <summary>
    /// 【主宰】：先给目标 1 层易伤，**随后**按目标**当前**易伤层数给自己加力量
    /// （`Dominate.OnPlay`）⇒ 目标身上易伤越多，这张牌换到的力量越多（2026-12-02 用户点名 C）。
    /// </summary>
    private const string DominateCard = "DOMINATE";

    /// <summary>
    /// 打**被扎穿的敌人**时有额外收益的原版牌（2026-12-02 用户点名 B）。
    /// 清单按 0.114 反编译源码逐张核对（全部 `Models/Cards/*.cs` 里引用 `ImpaledPower` 的那批）：
    /// <list type="bullet">
    /// <item>BowSmack / KiHop / Nail：目标有扎穿时追加效果（`CreatureIsImpaledByArrow`）；</item>
    /// <item>Recall / Uproot / Wrest：把目标身上的箭全部拔回（按"谁的箭"判定，多控下不能只看"敌人身上有箭"）；</item>
    /// <item>EpicRetrieval：这一击正好拔箭时回 3 能量（`HitCounter == 1` 才有）；</item>
    /// <item>WahHammer：目标带扎穿时伤害 ×2（原版任意来源，这里统一按"自己的箭"判，见下）。</item>
    /// </list>
    /// <para>ExplosiveArrows / SerratedArrows 虽然也吃扎穿，但它们是**给自己上的 Power**、不需要选目标，
    /// 因此不在本清单里（选目标管不到它们）。</para>
    /// </summary>
    private static readonly HashSet<string> KnownImpaleBenefitCards = new(StringComparer.Ordinal)
    {
        "BOW_SMACK",
        "KI_HOP",
        "NAIL",
        "RECALL",
        "UPROOT",
        "WREST",
        "EPIC_RETRIEVAL",
        "WAH_HAMMER",
    };

    /// <summary>【史诗取回】：这一击正好把箭拔出来（目标 `HitCounter == 1`）时回能，优先级要按"差几下拔箭"排。</summary>
    private const string EpicRetrievalCard = "EPIC_RETRIEVAL";

    /// <summary>"这张牌斩杀时有额外收益"的缓存（键 = 卡牌 entry，避免每张牌每次决策都查本地化）。</summary>
    private static readonly Dictionary<string, bool> _killBonusCache = new(StringComparer.Ordinal);

    // ------------------------------------------------------------------
    // 卡面估值（与评分大脑同一份实现）
    // ------------------------------------------------------------------

    /// <summary>
    /// 单目标伤害估值（2026-12-19 原版预览管线复用）：走 <see cref="WakuuCardEstimate"/> 的
    /// `Hook.ModifyDamage` 主干 + 卡牌专用变量补取（Damage / CalculatedDamage / OstyDamage /
    /// Repeat / HitCount / CalculatedHits），覆盖力量/虚弱/易伤/活力/钢笔尖/无实体及全部原版与第三方修正；
    /// 前提不满足或 Hook 抛异常时自动回退旧公式（<see cref="WakuuCardVarReader"/> + <see cref="WakuuCombatModifiers"/>）。
    /// </summary>
    /// <param name="target">
    /// 这张牌**打算打的目标**：传具体敌人时按该目标的易伤/格挡等修正算。传 null 表示不针对具体目标
    /// （不看目标侧修正）—— 供"还没选目标"的调用方使用。
    /// </param>
    internal static int EstimateDamage(CardModel card, Player owner, bool enemiesIntangible, Creature? target = null)
    {
        return EstimateDamageDetailed(card, owner, enemiesIntangible, target).TotalDamage;
    }

    /// <summary>同 <see cref="EstimateDamage"/>，返回来源 / 段数 / 试算明细（供评分 `hitCount` 与斩杀判据共用）。</summary>
    internal static WakuuDamageEstimate EstimateDamageDetailed(CardModel card, Player owner, bool enemiesIntangible, Creature? target = null)
    {
        return WakuuCardEstimate.EstimateDamage(card, owner, enemiesIntangible, target);
    }

    /// <summary>会不会斩杀指定敌人（原版试算精算，见 <see cref="WakuuCardEstimate.WouldKill"/>）。</summary>
    internal static bool WouldKill(CardModel card, Player owner, Creature enemy, out WakuuDamageEstimate estimate)
    {
        return WakuuCardEstimate.WouldKill(card, owner, enemy, out estimate);
    }

    /// <summary>格挡估值（原版 `Hook.ModifyBlock` 主干：卡面/计算格挡 + 敏捷/脆弱 + 格挡翻倍 + 第三方 Hook，失败回退旧公式）。</summary>
    internal static int EstimateBlock(CardModel card, Player owner)
    {
        return EstimateBlockDetailed(card, owner).Block;
    }

    /// <summary>同 <see cref="EstimateBlock"/>，额外带来源标记（回退旧公式时调用方补格挡翻倍，避免与 Hook 双算）。</summary>
    internal static WakuuBlockEstimate EstimateBlockDetailed(CardModel card, Player owner)
    {
        return WakuuCardEstimate.EstimateBlock(card, owner);
    }

    // ------------------------------------------------------------------
    // hook 状态读取（r453 方案 A1：只用于估值，读不到就按"没有该状态"处理）
    // ------------------------------------------------------------------

    /// <summary>攻击者身上有【虚弱】（造成攻击伤害 ×0.75）。</summary>
    internal static bool IsAttackerWeak(Player owner)
    {
        try
        {
            return owner.Creature.GetPowerAmount<WeakPower>() > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>目标身上有【易伤】（受到攻击伤害 ×1.5）。</summary>
    internal static bool IsVulnerable(Creature? target)
    {
        if (target == null)
        {
            return false;
        }

        try
        {
            return target.GetPowerAmount<VulnerablePower>() > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>自身有【脆弱】（获得格挡 ×0.75）。</summary>
    internal static bool IsFrail(Player owner)
    {
        try
        {
            return owner.Creature.GetPowerAmount<FrailPower>() > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>身上的【活力】层数（每层给**每一段**攻击 +1 伤害，整张牌结束才扣掉）。</summary>
    internal static int GetVigorAmount(Player owner)
    {
        try
        {
            return Math.Max(0, owner.Creature.GetPowerAmount<VigorPower>());
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// 【钢笔尖】是否**已经蓄满**（第 10 张攻击牌即将打出 ⇒ 这张攻击牌双倍伤害）。
    /// 原版 `PenNib.UpdateDisplay` 在 `AttacksPlayed == 9` 时把 `Status` 置为 `Active`
    /// （打出第 10 张后计数归零、状态回 `Normal`）⇒ 判据只看状态，不反射私有字段。
    /// </summary>
    internal static bool IsPenNibPrimed(Player owner)
    {
        try
        {
            foreach (RelicModel relic in owner.Relics)
            {
                if (relic?.Id.Entry == PenNibRelic && relic.Status == RelicStatus.Active)
                {
                    return true;
                }
            }
        }
        catch
        {
            // 第三方遗物读取出问题 ⇒ 按"没蓄满"处理（只影响估值，绝不阻塞出牌）。
        }

        return false;
    }

    /// <summary>
    /// 这张牌是不是"**X 费攻击牌，且此刻 X = 0**"（没能量、也没有【X 化合物】）。
    /// 2026-12-06 用户口径：X 费攻击（如【串刺】）在 X=0 时打出去 0 伤害，白花牌、白占出牌配额。
    /// X 的取值与游戏同源：`GetAmountToSpend()`（X 费 = 当前能量）+【X 化合物】的 +2（`ModifyXValue`）。
    /// </summary>
    internal static bool IsZeroValueXCostAttack(CardModel card, Player owner)
    {
        try
        {
            if (!card.EnergyCost.CostsX || card.Type != CardType.Attack)
            {
                return false;
            }

            return ResolveHostedXValue(card, owner) <= 0;
        }
        catch
        {
            // 第三方卡的费用读不出来 ⇒ 不拦（宁可照旧能打就打，也不要因为估值把牌扣死）。
            return false;
        }
    }

    /// <summary>托管侧估算的 X 值（能量 + 【X 化合物】加成），用于"零 X 不打"判据与日志。</summary>
    internal static int ResolveHostedXValue(CardModel card, Player owner)
    {
        int energy = card.EnergyCost.GetAmountToSpend();
        return Math.Max(0, energy + ChemicalXBonus(owner));
    }

    /// <summary>【X 化合物】给 X 费牌加的数值（原版 `ChemicalX.Increase` 默认 2）。</summary>
    private static int ChemicalXBonus(Player owner)
    {
        try
        {
            foreach (RelicModel relic in owner.Relics)
            {
                if (relic?.Id.Entry == ChemicalXRelic)
                {
                    return 2;
                }
            }
        }
        catch
        {
            // 读不到就按没有处理（只会让"零 X 不打"更保守地生效）。
        }

        return 0;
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

    // ------------------------------------------------------------------
    // 愚者射击牌：没有箭时打出去什么都不结算
    // ------------------------------------------------------------------

    /// <summary>
    /// 这张牌此刻是"射击牌但没有可用箭"（2026-12-02 用户点名 A）。判据本体在纯逻辑
    /// <see cref="WakuuShootArrowPolicy"/>；这里只负责读游戏信号（`CardTag.Shoot` + `ArrowCmd`）。
    ///
    /// ⚠ 必须"此刻"现读：箭会被打出去（`ArrowStatus.Away`），也会在敌人被打中 3 次 / 死亡时拔回来，
    /// 同一回合内状态会变；把结论记进"本回合名单"会让回来的箭用不上。
    /// ⚠ 读不到就**不拦**（第三方卡自定义标签 / 非战斗上下文 / 异常）—— 宁可白打一张，也不要错杀能用的牌。
    /// </summary>
    internal static bool IsShootWithoutArrow(CardModel card, Player owner)
    {
        try
        {
            // 不在战斗内（没有 PlayerCombatState）时不存在"箭在敌人身上"这回事，不参与判断。
            if (owner.PlayerCombatState == null)
            {
                return false;
            }

            if (!card.Tags.Contains(CardTag.Shoot))
            {
                return false;
            }

            return WakuuShootArrowPolicy.ShouldSkipForNoArrow(
                isShootCard: true,
                hasAnyArrow: ArrowCmd.PlayerHasAnyArrows(owner));
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------------
    // 空堆选牌：从指定牌堆选牌、而该堆此刻没有可选的牌
    // ------------------------------------------------------------------

    /// <summary>
    /// 这张牌是不是"**从指定牌堆选牌，而该堆此刻没有可选的牌**"（2026-12-13 r471 局登记）。
    /// 打出去只会白花 1 费 + 1 张牌（【降灵】抽牌堆空时仍按 `score=60` 打出，选牌返回空集合）。
    ///
    /// 判据本体（卡表 + 空堆判断 + 锚点文案）在纯逻辑 <see cref="WakuuPileSelectionPolicy"/>；
    /// 这里只负责读游戏信号（`PileType.Draw/Discard` 的牌数、`CardType` / `CardTag.Shoot` 过滤、队友牌堆）。
    ///
    /// ⚠ 必须"此刻"现读：牌堆每打一张牌就变（抽牌 / 弃牌 / 洗回），不能记进"本回合名单"。
    /// ⚠ 认不出（第三方卡不在表里）或读不到（异常）一律**不拦** —— 宁可白打一张，也不要错杀能用的牌。
    /// ⚠ 与 <c>HasHostedPlayableCards</c> 共用同一份判据（r422/r429 教训：过滤点必须同源）。
    /// </summary>
    internal static bool IsEmptyPileSelection(CardModel card, Player owner)
    {
        return TryDescribeEmptyPileSelection(card, owner, out _);
    }

    /// <summary>
    /// 同 <see cref="IsEmptyPileSelection"/>，额外给出日志用的原因（如 `抽牌堆=0` / `抽牌堆无攻击牌`）。
    /// </summary>
    internal static bool TryDescribeEmptyPileSelection(CardModel card, Player owner, out string reason)
    {
        reason = string.Empty;
        try
        {
            if (!WakuuPileSelectionPolicy.TryDescribe(card.Id.Entry, out WakuuPileSelectionSpec spec))
            {
                return false;
            }

            int selectable = spec.TargetsAllyPile
                ? MaxSelectableOverOtherPlayers(in spec, owner)
                : CountSelectableInPile(in spec, owner);

            if (!WakuuPileSelectionPolicy.ShouldSkip(in spec, selectable))
            {
                return false;
            }

            reason = WakuuPileSelectionPolicy.DescribeEmptyReason(in spec);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>某个玩家身上那个牌堆里**符合过滤条件**的牌数（读不到 = 0）。</summary>
    private static int CountSelectableInPile(in WakuuPileSelectionSpec spec, Player player)
    {
        CardPile? pile = spec.Pile == WakuuPileSelectionPile.Draw
            ? PileType.Draw.GetPile(player)
            : PileType.Discard.GetPile(player);
        if (pile == null)
        {
            return 0;
        }

        IReadOnlyList<CardModel> cards = pile.Cards;
        if (spec.Filter == WakuuPileSelectionFilter.Any)
        {
            return cards.Count;
        }

        int count = 0;
        foreach (CardModel card in cards)
        {
            bool matched = spec.Filter switch
            {
                WakuuPileSelectionFilter.Skill => card.Type == CardType.Skill,
                WakuuPileSelectionFilter.Attack => card.Type == CardType.Attack,
                WakuuPileSelectionFilter.ShootTag => card.Tags.Contains(CardTag.Shoot),
                _ => true,
            };

            if (matched)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// 【指导】这类"选**队友**牌堆"的牌：只要还有任一队友的牌堆里有可选的牌就不算空
    /// （具体打给谁由大脑的目标选择决定，这里只回答"有没有得选"；一个队友都没有时退回看自己）。
    /// </summary>
    private static int MaxSelectableOverOtherPlayers(in WakuuPileSelectionSpec spec, Player owner)
    {
        ICombatState? combatState = owner.Creature?.CombatState;
        if (combatState == null)
        {
            return CountSelectableInPile(in spec, owner);
        }

        int best = 0;
        bool sawOther = false;
        foreach (Player player in combatState.Players)
        {
            if (ReferenceEquals(player, owner))
            {
                continue;
            }

            sawOther = true;
            int count = CountSelectableInPile(in spec, player);
            if (count > best)
            {
                best = count;
            }
        }

        return sawOther ? best : CountSelectableInPile(in spec, owner);
    }

    /// <summary>这张牌是不是【主宰】（按 entry 识别；第三方同名效果的牌暂不认，宁可退回通用选目标）。</summary>
    internal static bool IsDominate(CardModel card)
    {
        try
        {
            return string.Equals(card.Id.Entry, DominateCard, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 这张牌打**被扎穿的敌人**时是否有额外收益（见 <see cref="KnownImpaleBenefitCards"/>）。
    /// 只按 entry 认原版牌：第三方"吃扎穿"的牌机制各异，认不出来就退回通用选目标（不猜）。
    /// </summary>
    internal static bool HasImpaleBenefit(CardModel card)
    {
        try
        {
            return KnownImpaleBenefitCards.Contains(card.Id.Entry);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>是不是【史诗取回】（只有"这一击正好拔箭"（`HitCounter == 1`）才回能）。</summary>
    internal static bool IsEpicRetrieval(CardModel card)
    {
        try
        {
            return string.Equals(card.Id.Entry, EpicRetrievalCard, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 该敌人身上"**这个席位自己的**箭"的收益权重（2026-12-02 用户点名 B）。
    /// 返回 -1 = 没有被本席位的箭扎穿（不参与扎穿优先）。
    /// <list type="bullet">
    /// <item>普通吃扎穿的牌：**箭数越多越好**（Recall / Uproot / Wrest 一次拔回全部箭，BowSmack 等只要有扎穿就生效）；</item>
    /// <item>【史诗取回】：**离拔箭越近越好**（`HitCounter == 1` ⇒ 用 `4 - HitCounter` 折成正权重）。</item>
    /// </list>
    /// ⚠ 多控下必须按"谁的箭"判（`CreatureIsImpaledByPlayersArrow`）：另一个席位的箭拔不回来、也不算本席位的追加效果。
    /// </summary>
    internal static int DescribeImpaleWeight(CardModel card, Creature enemy, Player owner)
    {
        try
        {
            if (!ArrowCmd.CreatureIsImpaledByPlayersArrow(enemy, owner))
            {
                return -1;
            }

            ImpaledPower? impaled = enemy.GetPowerInstances<ImpaledPower>()
                .FirstOrDefault((power) => power.Applier == owner.Creature);
            if (impaled == null)
            {
                return -1;
            }

            if (IsEpicRetrieval(card))
            {
                // HitCounter 3 → 1，2 → 2，1 → 3（下一击就拔箭，回能在这一下）。
                return Math.Max(0, 4 - impaled.HitCounter);
            }

            return impaled.Arrows.Count;
        }
        catch
        {
            return -1;
        }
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
    // 斩杀收益牌留牌（2026-12-05 用户口径 D）
    // ------------------------------------------------------------------

    /// <summary>
    /// 这张牌现在该不该**留着不打**（斩杀收益牌）。口径（用户 2026-12-05 拍板）：
    /// ① 斩不掉任何非爪牙敌人 ⇒ 留；② 致死线（这回合会死）⇒ 照打；③ 手牌只剩它也留（空过回合）；
    /// ④ **只有带【消耗】的牌才留** —— 不消耗的牌打掉还能再抽回来，照旧能打就打。
    ///
    /// <para>⚠ ④ 读的是**卡面当前关键字**（`card.Keywords`：本体关键字 + 附魔/Power 增删后的结果），
    /// **不是按卡名判断**。附魔【灵魂之力】`SoulsPower.OnEnchant` 会 `CardCmd.RemoveKeyword(Exhaust)`
    /// （`CardModel.RemoveKeyword` 直接从 `LocalKeywords` 里删，战斗内克隆也照抄这份状态）⇒
    /// 被它去掉消耗的狂宴 / 狩猎此时就是"不消耗"，必须照打。</para>
    ///
    /// <para>⚠ 与评分大脑共用 <see cref="DescribeKillBonusTargetEffectiveHp"/> /
    /// <see cref="IsLethalDanger"/>，并与 <c>HasHostedPlayableCards</c> 同源 ——
    /// 口径分叉就会出现 r422 那种"收口说还有牌、看门狗空转"的死锁。</para>
    /// </summary>
    internal static bool ShouldHoldKillBonusCard(Player owner, CardModel card, ICombatState? combatState)
    {
        try
        {
            if (combatState == null || card.Type != CardType.Attack || !HasKillBonus(card))
            {
                return false;
            }

            // 口径 ④：只有【消耗】牌才值得留 —— 这一下不交就永久少了；不消耗的牌可以再抽回来。
            // 关键：按**当前关键字**判，附魔【灵魂之力】已经把 Exhaust 去掉的牌会走到这里返回 false。
            if (!card.Keywords.Contains(CardKeyword.Exhaust))
            {
                return false;
            }

            // 伤害读数拿不到（第三方卡没有 Damage 变量 / 类型不符）时按"照打"处理：
            // 留牌规则只在**能算出伤害**时才敢下判断，否则会把一张永远"斩不掉"的牌扣死在手里。
            // 2026-12-19：斩杀判定走原版试算（`WouldKill` → `GetDamageResultsPreview` 的 `WasTargetKilled`，
            // 覆盖格挡吸收 / 重定向 / HP 损失修正）；目标仍取最薄血的非爪牙（有效血量 = 当前血 + 格挡）。
            Creature? killTarget = DescribeKillBonusTarget(combatState);
            WakuuDamageEstimate killEstimate = default;
            bool canKill = killTarget != null && WouldKill(card, owner, killTarget, out killEstimate);
            int estimatedDamage = killEstimate.TotalDamage;
            if (killTarget == null)
            {
                // 场上没有可斩的非爪牙目标：仍按"能不能读出伤害"决定留/打（旧口径保持一致）。
                estimatedDamage = EstimateDamage(card, owner, AreAllHittableEnemiesAttackWasted(combatState), target: null);
            }

            if (estimatedDamage <= 0 && !canKill)
            {
                return false;
            }

            return WakuuKillBonusHoldPolicy.ShouldHold(
                hasKillBonus: true,
                isAttack: true,
                consumes: true,
                canKill: canKill,
                lethalDanger: IsLethalDanger(owner, combatState));
        }
        catch
        {
            // 第三方卡数据读不出来时按"照打"处理（回到旧行为）—— 留牌判据绝不阻塞出牌链。
            return false;
        }
    }

    /// <summary>
    /// 这张牌是"斩杀收益攻击牌"但**当前没有【消耗】**（口径 ④ 不适用，照旧能打就打）。
    /// 只用于日志留痕 —— 实机验证附魔【灵魂之力】有没有把消耗去掉时，直接 grep 这条锚点。
    /// </summary>
    internal static bool IsNonConsumedKillBonusCard(CardModel card)
    {
        try
        {
            return card.Type == CardType.Attack
                && HasKillBonus(card)
                && !card.Keywords.Contains(CardKeyword.Exhaust);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>所有可打击敌人是否都"打上去白打"（无实体 / 免伤）—— 与评分大脑喂给伤害粗估的旗标同一口径。</summary>
    private static bool AreAllHittableEnemiesAttackWasted(ICombatState combatState)
    {
        bool any = false;
        foreach (Creature enemy in combatState.HittableEnemies)
        {
            if (enemy == null || !enemy.IsAlive)
            {
                continue;
            }

            any = true;
            if (!WakuuEnemyTargeting.IsAttackWasted(enemy))
            {
                return false;
            }
        }

        return any;
    }

    /// <summary>
    /// 最薄血的**非爪牙**且打得动的敌人（有效血量最小）；没有这样的敌人时 null。
    /// 与 <see cref="DescribeKillBonusTargetEffectiveHp"/> 同一口径 —— 拆成"目标 + 血量"两份，
    /// 是为了让伤害估值能按**这个目标身上的易伤**算（r453）。
    /// </summary>
    internal static Creature? DescribeKillBonusTarget(ICombatState? combatState)
    {
        if (combatState == null)
        {
            return null;
        }

        Creature? best = null;
        int bestEffective = -1;
        foreach (Creature enemy in combatState.HittableEnemies)
        {
            if (enemy == null
                || !enemy.IsAlive
                || !enemy.IsPrimaryEnemy
                || WakuuEnemyTargeting.IsDamageImmune(enemy))
            {
                continue;
            }

            int effective = EffectiveHpOf(enemy);
            if (bestEffective < 0 || effective < bestEffective)
            {
                bestEffective = effective;
                best = enemy;
            }
        }

        return best;
    }

    /// <summary>
    /// 敌人的有效血量 = **当前血 + 格挡**（原版先扣格挡、再扣血 ⇒ 需要这么多总伤害才能击杀）；
    /// null ⇒ -1。2026-12-19 修正：旧口径 `CurrentHp - Block` 会把带格挡敌人判得更容易被斩杀（差 2×格挡）。
    /// </summary>
    internal static int EffectiveHpOf(Creature? enemy)
    {
        return enemy == null ? -1 : WakuuDamageMath.RequiredDamage(enemy.CurrentHp, enemy.Block);
    }

    /// <summary>
    /// 最薄血的**非爪牙**且打得动的敌人的有效血量（当前血 + 格挡）；没有这样的敌人时 -1。
    /// 与评分大脑的 `KillBonusTargetEffectiveHp` 同一口径（r428 用户口径：爪牙会跟着主敌人死，不值得为它留牌）。
    /// </summary>
    internal static int DescribeKillBonusTargetEffectiveHp(ICombatState? combatState)
    {
        return EffectiveHpOf(DescribeKillBonusTarget(combatState));
    }

    /// <summary>
    /// 致死线（与评分大脑同一口径）：本回合粗估来袭总伤害 ≥ 「当前血 + 格挡」。
    /// 估不到伤害时恒 false（保守：不因为估算异常去改变出牌决策）。
    /// </summary>
    internal static bool IsLethalDanger(Player owner, ICombatState? combatState)
    {
        if (combatState == null || owner.Creature == null)
        {
            return false;
        }

        int incoming = LocalWakuuThreatEstimate.EstimateIncomingDamage(combatState);
        return incoming > 0 && incoming >= owner.Creature.CurrentHp + owner.Creature.Block;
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
                int effective = EffectiveHpOf(enemy);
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

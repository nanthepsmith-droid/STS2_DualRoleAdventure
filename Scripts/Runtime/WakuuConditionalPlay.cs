#nullable enable

using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>队友手里一张「能打出的斩杀收益牌」（`HasKillBonus` 且 `CanPlay()`）。</summary>
internal readonly struct WakuuTeammateKillCard
{
    public WakuuTeammateKillCard(Player player, CardModel card)
    {
        Player = player;
        Card = card;
    }

    public Player Player { get; }

    public CardModel Card { get; }

    public string Label => $"{Player.NetId}:{Card.Id.Entry}";
}

/// <summary>
/// 「给队友的斩杀牌留血」的现场结果：哪些非爪牙主敌人被队友的可打出斩杀收益牌盯上了。
/// 没有队友能斩杀的目标时恒为 <see cref="Inactive"/>（所有判据零开销短路）。
/// </summary>
internal sealed class WakuuKillReservation
{
    internal static readonly WakuuKillReservation Inactive = new(
        false,
        Array.Empty<WakuuTeammateKillCard>(),
        new Dictionary<Creature, string>(ReferenceEqualityComparer.Instance));

    internal WakuuKillReservation(
        bool active,
        IReadOnlyList<WakuuTeammateKillCard> killCards,
        Dictionary<Creature, string> reservedEnemies)
    {
        Active = active;
        KillCards = killCards;
        ReservedEnemies = reservedEnemies;
    }

    /// <summary>至少有一只主敌人此刻被队友的斩杀收益牌盯上（才需要留血）。</summary>
    public bool Active { get; }

    /// <summary>队友手里能打出的斩杀收益牌（仅用于日志）。</summary>
    public IReadOnlyList<WakuuTeammateKillCard> KillCards { get; }

    /// <summary>被盯上的主敌人 → 日志标签（`席位:斩杀牌(伤害≥有效血)`）。</summary>
    public Dictionary<Creature, string> ReservedEnemies { get; }

    public string DescribeKillerLabels()
    {
        List<string> labels = new(KillCards.Count);
        foreach (WakuuTeammateKillCard card in KillCards)
        {
            labels.Add(card.Label);
        }

        return string.Join("/", labels);
    }
}

/// <summary>
/// 一次候选集重建 / 一次大脑决策用的**只读现场快照**（2026-12-18 三条候选加法共用）。
/// 刻意一次算完，避免逐张牌重复枚举敌人 / 读牌堆（12 席性能线教训：热路径别反复分配列表）。
/// </summary>
internal sealed class WakuuConditionalPlaySnapshot
{
    internal static readonly WakuuConditionalPlaySnapshot Empty = new();

    public Player? Owner { get; init; }

    public ICombatState? Combat { get; init; }

    public IReadOnlyList<CardModel> HandCards { get; init; } = Array.Empty<CardModel>();

    public IReadOnlyList<Creature> HittableEnemies { get; init; } = Array.Empty<Creature>();

    public bool OstyMissing { get; init; }

    public int OrbCount { get; init; }

    public int AttackCardsInHand { get; init; }

    public bool HandHasSadness { get; init; }

    public bool AnyEnemyPoisoned { get; init; }

    public bool AnyEnemyImpaledByAnyArrow { get; init; }

    public bool AnyEnemyImpaledByOwnerArrow { get; init; }

    public int DrawPileCount { get; init; }

    public int DiscardPileCount { get; init; }

    public int ExhaustPileCount { get; init; }

    public bool DiscardHasPlayableAttack { get; init; }

    public bool DrawHasHiddenGemEligible { get; init; }

    public bool OwnerExhaustedCardThisTurn { get; init; }

    public WakuuKillReservation Reservation { get; init; } = WakuuKillReservation.Inactive;
}

/// <summary>
/// 瓦库托管出牌的「条件牌 / 华丽收场 / 队友斩杀留血」运行时判据（纯逻辑在
/// <see cref="WakuuConditionalPlayPolicy"/>，完整卡表与口径见那里）。
///
/// ⚠ 常量消费点：本文件的任何"跳过"结论都被
/// ① <c>LocalWakuuRelicRuntime.ResolveAutoplayHand</c>（喂给大脑的候选集）与
/// ② <c>LocalWakuuRelicRuntime.HasHostedPlayableCards</c>（看门狗 / 收口 / 结束回合门）
/// **同时消费** —— 少一处就是 r422 那种死锁。目标受限的牌（咕嘟冒泡 / 审判 / 钉刺 / 回收 /
/// 拔根 / 角力 / 时辰已到 / 模仿）另由两个大脑在选目标时按同一份条件过滤。
/// </summary>
internal static class WakuuConditionalPlay
{
    private const string GrandFinaleEntry = "GRAND_FINALE";
    private const string SacrificeEntry = "SACRIFICE";
    private const string ForgottenRitualEntry = "FORGOTTEN_RITUAL";
    private const string BubbleBubbleEntry = "BUBBLE_BUBBLE";
    private const string PactsEndEntry = "PACTS_END";
    private const string RestlessnessEntry = "RESTLESSNESS";
    private const string ImpatienceEntry = "IMPATIENCE";
    private const string JudgementEntry = "JUDGEMENT";
    private const string OptimismEntry = "OPTIMISM";
    private const string HiddenGemEntry = "HIDDEN_GEM";
    private const string NailEntry = "NAIL";
    private const string RecallEntry = "RECALL";
    private const string UprootEntry = "UPROOT";
    private const string WrestEntry = "WREST";
    private const string BeatDownEntry = "BEAT_DOWN";
    private const string HavocEntry = "HAVOC";
    private const string CascadeEntry = "CASCADE";
    private const string CatastropheEntry = "CATASTROPHE";
    private const string FiendFireEntry = "FIEND_FIRE";
    private const string BegoneEntry = "BEGONE";
    private const string FlorescenceEntry = "FLORESCENCE";
    private const string NightmareEntry = "NIGHTMARE";
    private const string TransfigureEntry = "TRANSFIGURE";
    private const string PurityEntry = "PURITY";
    private const string GuardsEntry = "GUARDS";
    private const string DualWieldEntry = "DUAL_WIELD";

    // ------------------------------------------------------------------
    // 现场快照（每次候选集重建 / 每次大脑决策算一次）
    // ------------------------------------------------------------------

    public static WakuuConditionalPlaySnapshot Capture(Player owner)
    {
        try
        {
            if (owner == null)
            {
                return WakuuConditionalPlaySnapshot.Empty;
            }

            ICombatState? combat = null;
            try
            {
                combat = owner.Creature?.CombatState;
            }
            catch
            {
                combat = null;
            }

            CardPile? handPile = SafePile(owner, PileType.Hand);
            IReadOnlyList<CardModel> handCards = handPile?.Cards ?? Array.Empty<CardModel>();
            IReadOnlyList<Creature> enemies = Array.Empty<Creature>();
            if (combat != null)
            {
                try
                {
                    enemies = combat.HittableEnemies;
                }
                catch
                {
                    enemies = Array.Empty<Creature>();
                }
            }

            CardPile? drawPile = SafePile(owner, PileType.Draw);
            CardPile? discardPile = SafePile(owner, PileType.Discard);
            CardPile? exhaustPile = SafePile(owner, PileType.Exhaust);

            bool ostyMissing = false;
            try
            {
                ostyMissing = owner.IsOstyMissing;
            }
            catch
            {
                ostyMissing = false;
            }

            int orbCount = 0;
            try
            {
                orbCount = owner.PlayerCombatState?.OrbQueue?.Orbs.Count ?? 0;
            }
            catch
            {
                orbCount = 0;
            }

            int attackCardsInHand = 0;
            bool handHasSadness = false;
            foreach (CardModel card in handCards)
            {
                try
                {
                    if (card == null)
                    {
                        continue;
                    }

                    if (card.Type == CardType.Attack)
                    {
                        attackCardsInHand++;
                    }

                    if (card is Sadness)
                    {
                        handHasSadness = true;
                    }
                }
                catch
                {
                    // 第三方卡读类型出问题 ⇒ 跳过这一张，不影响其余判据。
                }
            }

            bool anyPoisoned = false;
            bool anyImpaledByAnyArrow = false;
            bool anyImpaledByOwnerArrow = false;
            foreach (Creature enemy in enemies)
            {
                if (enemy == null || !enemy.IsAlive)
                {
                    continue;
                }

                try
                {
                    if (!anyPoisoned && enemy.GetPowerAmount<PoisonPower>() > 0)
                    {
                        anyPoisoned = true;
                    }
                }
                catch
                {
                    // 读不到当没有。
                }

                try
                {
                    if (!anyImpaledByAnyArrow && ArrowCmd.CreatureIsImpaledByArrow(enemy))
                    {
                        anyImpaledByAnyArrow = true;
                    }
                }
                catch
                {
                }

                try
                {
                    if (!anyImpaledByOwnerArrow && ArrowCmd.CreatureIsImpaledByPlayersArrow(enemy, owner))
                    {
                        anyImpaledByOwnerArrow = true;
                    }
                }
                catch
                {
                }
            }

            bool discardHasPlayableAttack = false;
            if (discardPile != null)
            {
                foreach (CardModel card in discardPile.Cards)
                {
                    try
                    {
                        if (card != null
                            && card.Type == CardType.Attack
                            && !card.Keywords.Contains(CardKeyword.Unplayable))
                        {
                            discardHasPlayableAttack = true;
                            break;
                        }
                    }
                    catch
                    {
                    }
                }
            }

            bool drawHasHiddenGemEligible = false;
            if (drawPile != null)
            {
                foreach (CardModel card in drawPile.Cards)
                {
                    try
                    {
                        if (card == null)
                        {
                            continue;
                        }

                        bool unplayable = card.Keywords.Contains(CardKeyword.Unplayable);
                        bool curseOrQuest = card.Type is CardType.Curse or CardType.Quest;
                        if (WakuuConditionalPlayPolicy.HiddenGemCardEligible(
                                unplayable,
                                curseOrQuest,
                                card.GetEnchantedReplayCount()))
                        {
                            drawHasHiddenGemEligible = true;
                            break;
                        }
                    }
                    catch
                    {
                    }
                }
            }

            bool exhaustedThisTurn = false;
            if (combat != null)
            {
                try
                {
                    foreach (CombatHistoryEntry entry in CombatManager.Instance.History.Entries)
                    {
                        if (entry is CardExhaustedEntry exhausted
                            && ReferenceEquals(exhausted.Actor, owner.Creature)
                            && exhausted.HappenedThisTurn(combat))
                        {
                            exhaustedThisTurn = true;
                            break;
                        }
                    }
                }
                catch
                {
                    exhaustedThisTurn = false;
                }
            }

            WakuuKillReservation reservation = CaptureKillReservation(owner, combat, enemies);

            return new WakuuConditionalPlaySnapshot
            {
                Owner = owner,
                Combat = combat,
                HandCards = handCards,
                HittableEnemies = enemies,
                OstyMissing = ostyMissing,
                OrbCount = orbCount,
                AttackCardsInHand = attackCardsInHand,
                HandHasSadness = handHasSadness,
                AnyEnemyPoisoned = anyPoisoned,
                AnyEnemyImpaledByAnyArrow = anyImpaledByAnyArrow,
                AnyEnemyImpaledByOwnerArrow = anyImpaledByOwnerArrow,
                DrawPileCount = drawPile?.Cards.Count ?? 0,
                DiscardPileCount = discardPile?.Cards.Count ?? 0,
                ExhaustPileCount = exhaustPile?.Cards.Count ?? 0,
                DiscardHasPlayableAttack = discardHasPlayableAttack,
                DrawHasHiddenGemEligible = drawHasHiddenGemEligible,
                OwnerExhaustedCardThisTurn = exhaustedThisTurn,
                Reservation = reservation,
            };
        }
        catch
        {
            // 任何现场读取失败 ⇒ 按"没有条件可判"处理（全部照常打，绝不误杀）。
            return WakuuConditionalPlaySnapshot.Empty;
        }
    }

    private static CardPile? SafePile(Player owner, PileType pileType)
    {
        try
        {
            return pileType.GetPile(owner);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>大脑决策用：只重建「队友斩杀牌留血」这一份现场（不必把整张快照都算一遍）。</summary>
    public static WakuuKillReservation CaptureKillReservationForDecision(Player owner, ICombatState? combat)
    {
        try
        {
            if (owner == null || combat == null)
            {
                return WakuuKillReservation.Inactive;
            }

            return CaptureKillReservation(owner, combat, combat.HittableEnemies);
        }
        catch
        {
            return WakuuKillReservation.Inactive;
        }
    }

    /// <summary>
    /// 选目标前过滤：① 去掉不满足这张牌目标条件（咕嘟冒泡要中毒 / 审判要血量达标 / 钉刺·回收·拔根·角力要扎穿 /
    /// 计算伤害类要对该目标算出 &gt;0）的敌人；② 去掉"打了会抢队友斩杀收益"的目标（本席位的斩杀收益牌除外）。
    /// 没有条件时原样返回同一个列表（零拷贝）。
    /// </summary>
    public static List<Creature> FilterEnemyTargetsForHostedPlay(
        List<Creature> enemies,
        CardModel card,
        Player owner,
        WakuuKillReservation? reservation)
    {
        if (enemies == null)
        {
            return new List<Creature>();
        }

        if (enemies.Count == 0)
        {
            return enemies;
        }

        try
        {
            if (HasEnemyTargetCondition(card))
            {
                enemies.RemoveAll((enemy) => enemy == null || !IsEnemyEligibleTarget(card, owner, enemy));
            }

            if (reservation != null
                && reservation.Active
                && !WakuuCardValue.HasKillBonus(card))
            {
                enemies.RemoveAll((enemy) => enemy == null || WouldStealReservedKillAgainst(card, owner, enemy, reservation));
            }
        }
        catch
        {
            // 过滤判据出问题 ⇒ 保持原列表（宁可照常打，不要误杀）。
        }

        return enemies;
    }

    // ------------------------------------------------------------------
    // ① 华丽收场优先
    // ------------------------------------------------------------------

    /// <summary>
    /// 这张牌是不是此刻应当**抢在所有牌前面先打**的【华丽收场】：
    /// 卡面可打出（= 抽牌堆为空）+ 场上至少有一只不是无实体、也不是无限血/护壳耗尽的敌人。
    /// </summary>
    public static bool IsGrandFinalePriority(CardModel card, Player owner, ICombatState? combat)
    {
        try
        {
            if (card == null || owner == null || combat == null)
            {
                return false;
            }

            if (!string.Equals(card.Id.Entry, GrandFinaleEntry, StringComparison.Ordinal))
            {
                return false;
            }

            if (!SafeCanPlay(card))
            {
                return false;
            }

            bool hasDamageableEnemy = false;
            foreach (Creature? enemy in combat.HittableEnemies)
            {
                if (enemy != null && enemy.IsAlive && !WakuuEnemyTargeting.IsAttackWasted(enemy))
                {
                    hasDamageableEnemy = true;
                    break;
                }
            }

            return WakuuConditionalPlayPolicy.ShouldPrioritizeGrandFinale(
                isGrandFinale: true,
                canPlay: true,
                hasHittableDamageableEnemy: hasDamageableEnemy);
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------------
    // ② 条件不满足 = 打出去白费
    // ------------------------------------------------------------------

    /// <summary>
    /// 这张牌此刻打出去是不是**什么都不会结算**（条件不满足）；true 时 <paramref name="reason"/> 为中文原因
    /// （写进被挡锚点，判读时不用再猜规则）。
    /// </summary>
    public static bool TryDescribeBlankCondition(
        CardModel card,
        Player owner,
        WakuuConditionalPlaySnapshot snap,
        out string reason)
    {
        reason = string.Empty;
        try
        {
            if (card == null || owner == null || snap == null)
            {
                return false;
            }

            string entry = card.Id.Entry;

            // 本来就不能打的牌（Unplayable 关键词：状态 / 诅咒等）不归这条判据管（另有诅咒/状态分档逻辑），
            // 免得日志里把"本来就打不出"的牌写成"条件不满足"。
            if (card.Keywords.Contains(CardKeyword.Unplayable))
            {
                return false;
            }

            // ① 奥斯提不在场：所有 `OstyAttack` 牌 +【牺牲】的伤害/格挡都包在 `CheckMissingWithAnim` 里。
            if (snap.OstyMissing && IsOstyGatedCard(card))
            {
                reason = "奥斯提不在场";
                return true;
            }

            // ② 要激发充能球的牌（OrbEvokeType != None）却没有充能球。
            //    ⚠ 【粉碎】`SHATTER` 也带 OrbEvokeType=All，但它先造成伤害再激发 —— 有伤害输出的牌不能按这条跳过。
            if (IsOrbEvokeCard(card) && snap.OrbCount <= 0 && !HasDirectDamageOutput(card))
            {
                reason = "没有充能球";
                return true;
            }

            // ③ 被遗忘的仪式：本回合还没消耗过牌。
            if (string.Equals(entry, ForgottenRitualEntry, StringComparison.Ordinal)
                && !snap.OwnerExhaustedCardThisTurn)
            {
                reason = "本回合未消耗过牌";
                return true;
            }

            // ④ 咕嘟冒泡：没有中毒的敌人（目标限定见 IsEnemyEligibleTarget）。
            if (string.Equals(entry, BubbleBubbleEntry, StringComparison.Ordinal)
                && !snap.AnyEnemyPoisoned)
            {
                reason = "没有中毒的敌人";
                return true;
            }

            // ⑤ 契约终结：消耗牌堆不足卡面阈值。
            if (string.Equals(entry, PactsEndEntry, StringComparison.Ordinal)
                && WakuuCardVarReader.TryReadInt(card, "Cards", out int requiredCards)
                && !WakuuConditionalPlayPolicy.PactsEndConditionMet(snap.ExhaustPileCount, requiredCards))
            {
                reason = $"消耗牌堆不足({snap.ExhaustPileCount}<{requiredCards})";
                return true;
            }

            // ⑥ 心神不宁 / 恶魔火焰：手牌数量条件（其它牌数按当前手牌逐张比对）。
            if (string.Equals(entry, RestlessnessEntry, StringComparison.Ordinal)
                || string.Equals(entry, FiendFireEntry, StringComparison.Ordinal))
            {
                int otherCards = CountOtherCardsInHand(snap, card);
                if (string.Equals(entry, RestlessnessEntry, StringComparison.Ordinal)
                    && !WakuuConditionalPlayPolicy.RestlessnessConditionMet(otherCards))
                {
                    reason = $"手牌不止它一张(其它={otherCards})";
                    return true;
                }

                if (string.Equals(entry, FiendFireEntry, StringComparison.Ordinal)
                    && !WakuuConditionalPlayPolicy.FiendFireConditionMet(otherCards))
                {
                    reason = "手牌只有它自己";
                    return true;
                }
            }

            // ⑦ 急躁：手上有攻击牌时不抽牌。
            if (string.Equals(entry, ImpatienceEntry, StringComparison.Ordinal)
                && !WakuuConditionalPlayPolicy.ImpatienceConditionMet(snap.AttackCardsInHand))
            {
                reason = $"手上有攻击牌({snap.AttackCardsInHand})";
                return true;
            }

            // ⑧ 审判：没有血量 ≤ 阈值的敌人（目标限定见 IsEnemyEligibleTarget）。
            if (string.Equals(entry, JudgementEntry, StringComparison.Ordinal)
                && WakuuCardVarReader.TryReadInt(card, "Threshold", out int judgementThreshold)
                && !HasHittableEnemyMeetingThreshold(snap, judgementThreshold))
            {
                reason = $"没有血量≤{judgementThreshold}的敌人";
                return true;
            }

            // ⑨ 乐观：手牌里没有【悲伤】。
            if (string.Equals(entry, OptimismEntry, StringComparison.Ordinal) && !snap.HandHasSadness)
            {
                reason = "手牌没有【悲伤】";
                return true;
            }

            // ⑩ 未掘宝石：抽牌堆没有可赋予重放的牌。
            if (string.Equals(entry, HiddenGemEntry, StringComparison.Ordinal)
                && !snap.DrawHasHiddenGemEligible)
            {
                reason = "抽牌堆没有可赋予重放的牌";
                return true;
            }

            // ⑪ 扎穿牌：目标身上没有对应的箭（目标限定见 IsEnemyEligibleTarget）。
            if (string.Equals(entry, NailEntry, StringComparison.Ordinal)
                && !snap.AnyEnemyImpaledByAnyArrow)
            {
                reason = "没有带箭的目标";
                return true;
            }

            if (IsOwnArrowGatedEntry(entry) && !snap.AnyEnemyImpaledByOwnerArrow)
            {
                reason = "没有自己的箭扎着的目标";
                return true;
            }

            // ⑫ 自动打出牌堆顶 / 弃牌堆的牌：没牌可打。
            if (string.Equals(entry, BeatDownEntry, StringComparison.Ordinal)
                && !snap.DiscardHasPlayableAttack)
            {
                reason = "弃牌堆没有可打出的攻击牌";
                return true;
            }

            // ⑫b 手牌选牌类（唯一的结算 = 从手牌里选牌做点什么）：手里没有别的牌可选 ⇒ 整张牌白费。
            if (IsOtherHandCardSelectionEntry(entry)
                && CountOtherCardsInHand(snap, card) <= 0)
            {
                reason = "手牌里没有别的牌可选";
                return true;
            }

            if (string.Equals(entry, DualWieldEntry, StringComparison.Ordinal)
                && CountOtherAttackOrPowerCardsInHand(snap, card) <= 0)
            {
                reason = "手牌里没有可复制的攻击/能力牌";
                return true;
            }

            if ((string.Equals(entry, HavocEntry, StringComparison.Ordinal)
                    || string.Equals(entry, CascadeEntry, StringComparison.Ordinal))
                && snap.DrawPileCount <= 0
                && snap.DiscardPileCount <= 0)
            {
                reason = "抽牌堆与弃牌堆都为空";
                return true;
            }

            if (string.Equals(entry, CatastropheEntry, StringComparison.Ordinal)
                && snap.DrawPileCount <= 0)
            {
                reason = "抽牌堆为空";
                return true;
            }

            // ⑬ 计算值为 0：读游戏自己的 CalculatedVar 求值（覆盖弹幕齐射 / 终结技 / 全身撞击 /
            //    心灵震慑 / 时辰已到 / 堆栈 / 海市蜃楼 / 飞刀陷阱 / 稳定节奏 / 同步 / 伏打 …）。
            if (TryDescribeCalculatedZeroAttack(card, snap, out reason))
            {
                return true;
            }

            if (TryDescribeCalculatedZeroBlock(card, snap, owner, out reason))
            {
                return true;
            }

            if (TryDescribeSingleCalculatedZero(card, owner, out reason))
            {
                return true;
            }

            return false;
        }
        catch
        {
            reason = string.Empty;
            return false;
        }
    }

    public static bool IsConditionalBlank(
        CardModel card,
        Player owner,
        WakuuConditionalPlaySnapshot snap,
        out string reason)
    {
        return TryDescribeBlankCondition(card, owner, snap, out reason);
    }

    private static bool IsOstyGatedCard(CardModel card)
    {
        try
        {
            return card.Tags.Contains(CardTag.OstyAttack)
                || string.Equals(card.Id.Entry, SacrificeEntry, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsOrbEvokeCard(CardModel card)
    {
        try
        {
            return card.OrbEvokeType != OrbEvokeType.None;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>这张牌自己有没有直接的伤害数值（Damage / OstyDamage / CalculatedDamage）。读不到按"有"处理（不误杀）。</summary>
    private static bool HasDirectDamageOutput(CardModel card)
    {
        try
        {
            DynamicVarSet vars = card.DynamicVars;
            return vars.ContainsKey("Damage")
                || vars.ContainsKey("OstyDamage")
                || vars.ContainsKey("CalculatedDamage");
        }
        catch
        {
            return true;
        }
    }

    private static bool IsOwnArrowGatedEntry(string entry)
    {
        return string.Equals(entry, RecallEntry, StringComparison.Ordinal)
            || string.Equals(entry, UprootEntry, StringComparison.Ordinal)
            || string.Equals(entry, WrestEntry, StringComparison.Ordinal);
    }

    /// <summary>
    /// 唯一效果是"从手牌里选一张/若干张牌做点什么"的牌（【下去！】/【绽放】/【夜魇】/【变形】/【洁净】/【卫兵】）：
    /// 手里没有别的牌可选时整张牌无结算（有的还带费用 / 消耗）。
    /// </summary>
    private static bool IsOtherHandCardSelectionEntry(string entry)
    {
        return string.Equals(entry, BegoneEntry, StringComparison.Ordinal)
            || string.Equals(entry, FlorescenceEntry, StringComparison.Ordinal)
            || string.Equals(entry, NightmareEntry, StringComparison.Ordinal)
            || string.Equals(entry, TransfigureEntry, StringComparison.Ordinal)
            || string.Equals(entry, PurityEntry, StringComparison.Ordinal)
            || string.Equals(entry, GuardsEntry, StringComparison.Ordinal);
    }

    private static int CountOtherAttackOrPowerCardsInHand(WakuuConditionalPlaySnapshot snap, CardModel card)
    {
        int count = 0;
        foreach (CardModel handCard in snap.HandCards)
        {
            if (handCard == null || ReferenceEquals(handCard, card))
            {
                continue;
            }

            try
            {
                if (handCard.Type is CardType.Attack or CardType.Power)
                {
                    count++;
                }
            }
            catch
            {
            }
        }

        return count;
    }

    private static int CountOtherCardsInHand(WakuuConditionalPlaySnapshot snap, CardModel card)
    {
        int others = 0;
        foreach (CardModel handCard in snap.HandCards)
        {
            if (handCard != null && !ReferenceEquals(handCard, card))
            {
                others++;
            }
        }

        return others;
    }

    private static bool HasHittableEnemyMeetingThreshold(WakuuConditionalPlaySnapshot snap, int threshold)
    {
        foreach (Creature enemy in snap.HittableEnemies)
        {
            if (enemy == null || !enemy.IsAlive)
            {
                continue;
            }

            if (WakuuConditionalPlayPolicy.JudgementTargetEligible(enemy.CurrentHp, threshold))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>这张牌是不是游戏本体卡（`MegaCrit.Sts2.Core.Models.Cards` 命名空间）—— 计算型变量判据只对本体卡生效，第三方卡不猜。</summary>
    private static bool IsBaseGameCard(CardModel card)
    {
        try
        {
            return card != null
                && string.Equals(card.GetType().Namespace, "MegaCrit.Sts2.Core.Models.Cards", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>攻击牌：`CalculatedHits`（命中次数）或 `CalculatedDamage`（计算伤害）求值为 0 ⇒ 0 输出。</summary>
    private static bool TryDescribeCalculatedZeroAttack(CardModel card, WakuuConditionalPlaySnapshot snap, out string reason)
    {
        reason = string.Empty;
        try
        {
            if (card.Type != CardType.Attack || !IsBaseGameCard(card))
            {
                return false;
            }

            if (card.DynamicVars.TryGetValue("CalculatedHits", out DynamicVar? hitVar)
                && hitVar is CalculatedVar hitsCalc)
            {
                decimal hits = hitsCalc.Calculate(null);
                if (WakuuConditionalPlayPolicy.IsZeroCalculated(hits))
                {
                    reason = $"计算命中次数为0({hits})";
                    return true;
                }

                return false;
            }

            if (card.DynamicVars.TryGetValue("CalculatedDamage", out DynamicVar? damageVar)
                && damageVar is CalculatedVar damageCalc)
            {
                decimal best = decimal.MinValue;
                bool evaluated = false;
                foreach (Creature enemy in snap.HittableEnemies)
                {
                    if (enemy == null || !enemy.IsAlive)
                    {
                        continue;
                    }

                    decimal value = damageCalc.Calculate(enemy);
                    evaluated = true;
                    if (value > best)
                    {
                        best = value;
                    }
                }

                if (!evaluated)
                {
                    best = damageCalc.Calculate(null);
                }

                if (WakuuConditionalPlayPolicy.IsZeroCalculated(best))
                {
                    reason = $"计算伤害为0({best})";
                    return true;
                }
            }

            return false;
        }
        catch
        {
            reason = string.Empty;
            return false;
        }
    }

    /// <summary>
    /// 非攻击牌且没有伤害输出、只有 `CalculatedBlock`：计算格挡为 0 ⇒ 白花费用（堆栈 / 海市蜃楼 /
    /// 模仿 / 恶魔之盾 / 牺牲）。
    /// </summary>
    private static bool TryDescribeCalculatedZeroBlock(
        CardModel card,
        WakuuConditionalPlaySnapshot snap,
        Player owner,
        out string reason)
    {
        reason = string.Empty;
        try
        {
            if (card.Type == CardType.Attack || !IsBaseGameCard(card))
            {
                return false;
            }

            if (!card.DynamicVars.TryGetValue("CalculatedBlock", out DynamicVar? blockVar)
                || blockVar is not CalculatedVar blockCalc)
            {
                return false;
            }

            if (card.DynamicVars.ContainsKey("Damage")
                || card.DynamicVars.ContainsKey("OstyDamage")
                || card.DynamicVars.ContainsKey("CalculatedDamage"))
            {
                return false;
            }

            decimal best = decimal.MinValue;
            bool evaluated = false;
            if (card.TargetType == TargetType.AnyAlly && snap.Combat != null)
            {
                // 与两个大脑的 AnyAlly 目标池一致：只算"其它存活的玩家盟友"（大脑不会把 AnyAlly 指向自己）。
                foreach (Creature? ally in snap.Combat.Allies)
                {
                    if (ally == null
                        || !ally.IsAlive
                        || !ally.IsPlayer
                        || ReferenceEquals(ally, owner.Creature))
                    {
                        continue;
                    }

                    decimal value = blockCalc.Calculate(ally);
                    evaluated = true;
                    if (value > best)
                    {
                        best = value;
                    }
                }
            }

            if (!evaluated)
            {
                best = blockCalc.Calculate(owner.Creature);
                evaluated = true;
            }

            if (evaluated && WakuuConditionalPlayPolicy.IsZeroCalculated(best))
            {
                reason = $"计算格挡为0({best})";
                return true;
            }

            return false;
        }
        catch
        {
            reason = string.Empty;
            return false;
        }
    }

    /// <summary>
    /// 只有单个「Calculated*」变量、没有常规伤害/格挡/命中变量的牌（飞刀陷阱 / 稳定节奏 / 同步 / 伏打）：
    /// 该变量求值为 0 ⇒ 整张牌无效果。
    /// </summary>
    private static bool TryDescribeSingleCalculatedZero(CardModel card, Player owner, out string reason)
    {
        reason = string.Empty;
        try
        {
            if (!IsBaseGameCard(card))
            {
                return false;
            }

            DynamicVarSet vars = card.DynamicVars;
            if (vars.ContainsKey("Damage")
                || vars.ContainsKey("OstyDamage")
                || vars.ContainsKey("Block")
                || vars.ContainsKey("CalculatedDamage")
                || vars.ContainsKey("CalculatedBlock")
                || vars.ContainsKey("CalculatedHits"))
            {
                return false;
            }

            CalculatedVar? calculated = null;
            string? calculatedName = null;
            foreach (KeyValuePair<string, DynamicVar> pair in vars)
            {
                if (pair.Value is CalculatedVar cv
                    && pair.Key.StartsWith("Calculated", StringComparison.Ordinal))
                {
                    calculated = cv;
                    calculatedName = pair.Key;
                    break;
                }
            }

            if (calculated == null)
            {
                return false;
            }

            decimal value = calculated.Calculate(owner.Creature);
            if (WakuuConditionalPlayPolicy.IsZeroCalculated(value))
            {
                reason = $"计算值为0({calculatedName}={value})";
                return true;
            }

            return false;
        }
        catch
        {
            reason = string.Empty;
            return false;
        }
    }

    // ------------------------------------------------------------------
    // 目标条件（与 TryDescribeBlankCondition 同一份条件；两个大脑共用）
    // ------------------------------------------------------------------

    /// <summary>这张牌对「指向敌人」的目标有没有额外条件（没有条件时调用方可以跳过逐敌人过滤）。</summary>
    public static bool HasEnemyTargetCondition(CardModel card)
    {
        try
        {
            if (card == null)
            {
                return false;
            }

            string entry = card.Id.Entry;
            if (string.Equals(entry, BubbleBubbleEntry, StringComparison.Ordinal)
                || string.Equals(entry, JudgementEntry, StringComparison.Ordinal)
                || string.Equals(entry, NailEntry, StringComparison.Ordinal)
                || IsOwnArrowGatedEntry(entry))
            {
                return true;
            }

            // 计算伤害类牌：对某些目标算出 0（例如【时辰已到】只对带【灾厄】的目标有伤害）。
            return IsBaseGameCard(card) && card.DynamicVars.ContainsKey("CalculatedDamage");
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 该敌人能否作为这张牌的有效目标（无条件限制的牌对任何存活敌人都返回 true）。
    /// 判据与 <see cref="TryDescribeBlankCondition"/> 的"有没有满足条件的敌人"完全同源。
    /// </summary>
    public static bool IsEnemyEligibleTarget(CardModel card, Player owner, Creature enemy)
    {
        try
        {
            if (card == null || enemy == null || !enemy.IsAlive)
            {
                return false;
            }

            string entry = card.Id.Entry;
            if (string.Equals(entry, BubbleBubbleEntry, StringComparison.Ordinal))
            {
                return enemy.GetPowerAmount<PoisonPower>() > 0;
            }

            if (string.Equals(entry, JudgementEntry, StringComparison.Ordinal))
            {
                if (!WakuuCardVarReader.TryReadInt(card, "Threshold", out int threshold))
                {
                    return true;
                }

                return WakuuConditionalPlayPolicy.JudgementTargetEligible(enemy.CurrentHp, threshold);
            }

            if (string.Equals(entry, NailEntry, StringComparison.Ordinal))
            {
                return ArrowCmd.CreatureIsImpaledByArrow(enemy);
            }

            if (IsOwnArrowGatedEntry(entry))
            {
                return ArrowCmd.CreatureIsImpaledByPlayersArrow(enemy, owner);
            }

            if (IsBaseGameCard(card)
                && card.DynamicVars.TryGetValue("CalculatedDamage", out DynamicVar? damageVar)
                && damageVar is CalculatedVar damageCalc)
            {
                return damageCalc.Calculate(enemy) > 0m;
            }

            return true;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// 这张牌对「指向盟友」的目标有没有条件（目前 = 计算格挡类【模仿】：目标自己必须有格挡）。
    /// </summary>
    public static bool IsAllyEligibleTarget(CardModel card, Creature ally)
    {
        try
        {
            if (card == null || ally == null || !ally.IsAlive)
            {
                return false;
            }

            if (card.TargetType == TargetType.AnyAlly
                && card.DynamicVars.TryGetValue("CalculatedBlock", out DynamicVar? blockVar)
                && blockVar is CalculatedVar blockCalc)
            {
                return blockCalc.Calculate(ally) > 0m;
            }

            return true;
        }
        catch
        {
            return true;
        }
    }

    // ------------------------------------------------------------------
    // ③ 给队友的斩杀牌留血
    // ------------------------------------------------------------------

    /// <summary>
    /// 扫其它玩家（真人 / 瓦库）的手牌：有没有"此刻能打出、且现在就能斩杀某只非爪牙主敌人"的
    /// 斩杀收益牌（<see cref="WakuuCardValue.HasKillBonus"/>）；有就把那些主敌人标记为"留给队友"。
    /// </summary>
    private static WakuuKillReservation CaptureKillReservation(
        Player owner,
        ICombatState? combat,
        IReadOnlyList<Creature> hittableEnemies)
    {
        try
        {
            if (combat == null)
            {
                return WakuuKillReservation.Inactive;
            }

            List<WakuuTeammateKillCard> killCards = new();
            foreach (Creature? ally in combat.Allies)
            {
                try
                {
                    if (ally == null
                        || ReferenceEquals(ally, owner.Creature)
                        || !ally.IsAlive
                        || !ally.IsPlayer)
                    {
                        continue;
                    }

                    Player? teammate = ally.Player;
                    if (teammate == null || ReferenceEquals(teammate, owner))
                    {
                        continue;
                    }

                    bool ready;
                    try
                    {
                        ready = CombatManager.Instance.IsPlayerReadyToEndTurn(teammate);
                    }
                    catch
                    {
                        ready = false;
                    }

                    if (ready)
                    {
                        continue; // 队友这回合已经结束回合 ⇒ 这张牌打不出来了
                    }

                    CardPile? hand = SafePile(teammate, PileType.Hand);
                    if (hand == null)
                    {
                        continue;
                    }

                    foreach (CardModel card in hand.Cards)
                    {
                        try
                        {
                            if (card == null
                                || card.Type != CardType.Attack
                                || !WakuuCardValue.HasKillBonus(card))
                            {
                                continue;
                            }

                            if (!SafeCanPlay(card))
                            {
                                continue; // 能量不够 / 被钩子拦住 ⇒ "打不出"
                            }

                            killCards.Add(new WakuuTeammateKillCard(teammate, card));
                        }
                        catch
                        {
                            // 第三方卡读取出问题 ⇒ 跳过这张。
                        }
                    }
                }
                catch
                {
                    // 某个队友读取失败不影响其它队友。
                }
            }

            if (killCards.Count == 0)
            {
                return WakuuKillReservation.Inactive;
            }

            bool lethalDanger = false;
            try
            {
                lethalDanger = WakuuCardValue.IsLethalDanger(owner, combat);
            }
            catch
            {
                lethalDanger = false;
            }

            Dictionary<Creature, string> reserved = new(ReferenceEqualityComparer.Instance);
            if (!lethalDanger)
            {
                foreach (Creature enemy in hittableEnemies)
                {
                    try
                    {
                        if (enemy == null || !enemy.IsAlive || !enemy.IsPrimaryEnemy)
                        {
                            continue; // 爪牙（SecondaryEnemy）会跟着主敌人死，不为它留血
                        }

                        if (WakuuEnemyTargeting.IsDamageImmune(enemy))
                        {
                            continue;
                        }

                        int effective = Math.Max(0, enemy.CurrentHp - enemy.Block);
                        foreach (WakuuTeammateKillCard killer in killCards)
                        {
                            int estimated = EstimateCardDamageAgainst(killer.Card, killer.Player, enemy);
                            bool canFinish = estimated > 0 && estimated >= effective;
                            if (!WakuuConditionalPlayPolicy.EnemyReservedForTeammateKill(
                                    isPrimaryEnemy: true,
                                    teammateKillCardCanFinishNow: canFinish,
                                    ownerInLethalDanger: lethalDanger))
                            {
                                continue;
                            }

                            reserved[enemy] = $"{killer.Label}(伤害{estimated}≥有效血{effective})";
                            break;
                        }
                    }
                    catch
                    {
                        // 某只敌人读取出问题 ⇒ 不为它留血。
                    }
                }
            }

            return reserved.Count == 0
                ? WakuuKillReservation.Inactive
                : new WakuuKillReservation(active: true, killCards, reserved);
        }
        catch
        {
            return WakuuKillReservation.Inactive;
        }
    }

    /// <summary>
    /// 这张牌此刻打到 <paramref name="enemy"/> 身上会不会把它打死（**留给队友斩杀判定专用**：
    /// 对【审判】按"血量达标即死"处理；对免伤敌人恒 false）。
    /// </summary>
    public static bool WouldStealReservedKillAgainst(
        CardModel card,
        Player owner,
        Creature enemy,
        WakuuKillReservation reservation)
    {
        try
        {
            if (card == null || owner == null || enemy == null || reservation == null || !reservation.Active)
            {
                return false;
            }

            if (!enemy.IsAlive || !reservation.ReservedEnemies.ContainsKey(enemy))
            {
                return false;
            }

            if (WakuuCardValue.HasKillBonus(card))
            {
                return false; // 本席位自己的斩杀收益牌照打（收益同样归到斩杀牌上）
            }

            if (WakuuEnemyTargeting.IsDamageImmune(enemy))
            {
                return false;
            }

            int effective = Math.Max(0, enemy.CurrentHp - enemy.Block);
            int estimated;
            if (string.Equals(card.Id.Entry, JudgementEntry, StringComparison.Ordinal))
            {
                if (!WakuuCardVarReader.TryReadInt(card, "Threshold", out int threshold)
                    || !WakuuConditionalPlayPolicy.JudgementTargetEligible(enemy.CurrentHp, threshold))
                {
                    return false;
                }

                estimated = effective; // 即死：按能斩杀处理
            }
            else
            {
                estimated = EstimateCardDamageAgainst(card, owner, enemy);
            }

            return WakuuConditionalPlayPolicy.WouldStealReservedKill(
                cardHasKillBonus: false,
                targetReserved: true,
                estimatedDamage: estimated,
                targetEffectiveHp: effective);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 候选集口径：这张牌此刻是不是该跳过（打了会抢掉队友斩杀牌到手的击杀）。
    /// 目标类型不同的判定：
    /// ① 全体/随机敌人：任意一只被保留的主敌人会被这张牌打死 ⇒ 跳过（无法绕开）；
    /// ② 单体敌人：**所有**满足条件的目标都会抢击杀才跳过；还有安全目标就留着（大脑选目标时会避开）。
    /// </summary>
    public static bool TryDescribeReservedKillSkip(
        CardModel card,
        Player owner,
        WakuuConditionalPlaySnapshot snap,
        out string reason)
    {
        reason = string.Empty;
        try
        {
            if (card == null || owner == null || snap == null)
            {
                return false;
            }

            WakuuKillReservation reservation = snap.Reservation;
            if (!reservation.Active || reservation.ReservedEnemies.Count == 0)
            {
                return false;
            }

            if (WakuuCardValue.HasKillBonus(card))
            {
                return false;
            }

            TargetType targetType = card.TargetType;
            if (targetType == TargetType.AllEnemies || targetType == TargetType.RandomEnemy)
            {
                foreach (KeyValuePair<Creature, string> pair in reservation.ReservedEnemies)
                {
                    Creature enemy = pair.Key;
                    if (enemy == null || !enemy.IsAlive)
                    {
                        continue;
                    }

                    if (WouldStealReservedKillAgainst(card, owner, enemy, reservation))
                    {
                        reason = $"会抢队友斩杀:{DescribeEnemy(enemy)},{pair.Value}";
                        return true;
                    }
                }

                return false;
            }

            if (targetType != TargetType.AnyEnemy)
            {
                return false;
            }

            int safeTargets = 0;
            int lethalReservedTargets = 0;
            string lethalDetail = string.Empty;
            // 目标池与两个大脑的攻击选目标口径一致：攻击牌只要还有"打得动"（非免伤）的敌人就只在其里挑，
            // 全免伤才退回全部敌人（带特效的攻击仍可打）。技能/其它按全部可打击敌人算。
            bool useDamageableOnly = false;
            if (card.Type == CardType.Attack)
            {
                foreach (Creature enemy in snap.HittableEnemies)
                {
                    if (enemy != null && enemy.IsAlive && !WakuuEnemyTargeting.IsDamageImmune(enemy))
                    {
                        useDamageableOnly = true;
                        break;
                    }
                }
            }

            foreach (Creature enemy in snap.HittableEnemies)
            {
                if (enemy == null || !enemy.IsAlive)
                {
                    continue;
                }

                if (useDamageableOnly && WakuuEnemyTargeting.IsDamageImmune(enemy))
                {
                    continue;
                }

                if (HasEnemyTargetCondition(card) && !IsEnemyEligibleTarget(card, owner, enemy))
                {
                    continue;
                }

                if (WouldStealReservedKillAgainst(card, owner, enemy, reservation))
                {
                    lethalReservedTargets++;
                    if (reservation.ReservedEnemies.TryGetValue(enemy, out string? label))
                    {
                        lethalDetail = $"会抢队友斩杀:{DescribeEnemy(enemy)},{label}";
                    }
                }
                else
                {
                    safeTargets++;
                }
            }

            if (lethalReservedTargets > 0
                && !WakuuConditionalPlayPolicy.HasSafeTargetForReservedKill(cardHasKillBonus: false, safeTargets))
            {
                reason = lethalDetail;
                return true;
            }

            return false;
        }
        catch
        {
            reason = string.Empty;
            return false;
        }
    }

    /// <summary>收口判据口径（供 <c>HasHostedPlayableCards</c> 逐张调用）。</summary>
    public static bool IsReservedKillSkip(
        CardModel card,
        Player owner,
        WakuuConditionalPlaySnapshot snap,
        out string reason)
    {
        return TryDescribeReservedKillSkip(card, owner, snap, out reason);
    }

    private static string DescribeEnemy(Creature enemy)
    {
        try
        {
            return enemy.Monster?.Id.Entry ?? "enemy";
        }
        catch
        {
            return "enemy";
        }
    }

    /// <summary>
    /// 这张牌对某个敌人打上去的粗估伤害（与 <see cref="WakuuCardValue.EstimateDamage"/> 同源口径，
    /// 并补上 `CalculatedDamage` / `CalculatedHits` 两类计算型伤害；读不到一律 0）。
    /// </summary>
    public static int EstimateCardDamageAgainst(CardModel card, Player owner, Creature enemy)
    {
        try
        {
            if (card == null || owner == null || enemy == null || !enemy.IsAlive)
            {
                return 0;
            }

            if (WakuuEnemyTargeting.IsDamageImmune(enemy))
            {
                return 0;
            }

            bool intangible = WakuuEnemyTargeting.IsIntangible(enemy);
            int perHit = 0;
            bool fromOsty = false;
            if (!WakuuCardVarReader.TryReadEnchantedInt(card, "Damage", out perHit))
            {
                perHit = 0;
                if (card.DynamicVars.TryGetValue("CalculatedDamage", out DynamicVar? damageVar)
                    && damageVar is CalculatedDamageVar calculatedDamage)
                {
                    perHit = Math.Max(0, (int)calculatedDamage.Calculate(enemy));
                    fromOsty = calculatedDamage.IsFromOsty;
                }
            }

            if (perHit <= 0)
            {
                return 0;
            }

            int hits = 1;
            if (card.DynamicVars.TryGetValue("CalculatedHits", out DynamicVar? hitVar)
                && hitVar is CalculatedVar calculatedHits)
            {
                hits = Math.Max(0, (int)calculatedHits.Calculate(enemy));
            }
            else
            {
                hits = WakuuVarMath.RepeatOrDefault(
                    WakuuCardVarReader.TryReadInt(card, "Repeat", out int repeat),
                    repeat);
            }

            if (hits <= 0)
            {
                return 0;
            }

            if (intangible)
            {
                return hits; // 无实体：每段固定 1 点
            }

            int strength = 0;
            if (!fromOsty)
            {
                try
                {
                    strength = owner.Creature.GetPowerAmount<StrengthPower>();
                }
                catch
                {
                    strength = 0;
                }
            }

            bool penNib = !fromOsty && card.Type == CardType.Attack && WakuuCardValue.IsPenNibPrimed(owner);
            int deliveredPerHit = WakuuCombatModifiers.AttackPerHit(
                perHit,
                strength,
                attackerWeak: !fromOsty && WakuuCardValue.IsAttackerWeak(owner),
                targetVulnerable: WakuuCardValue.IsVulnerable(enemy),
                vigor: fromOsty ? 0 : WakuuCardValue.GetVigorAmount(owner),
                damageDoubled: penNib);
            return Math.Max(0, deliveredPerHit * hits);
        }
        catch
        {
            return 0;
        }
    }

    private static bool SafeCanPlay(CardModel card)
    {
        try
        {
            return card.CanPlay();
        }
        catch
        {
            return false;
        }
    }
}

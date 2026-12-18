using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 启发式大脑（默认实现）：把 LocalWakuuRelicRuntime 出牌循环的决策逻辑原样搬入，
/// 行为零变化——取第一张可打牌（最左）+ ResolveTarget。
/// 其余派生能力（计划路径/选牌作答）当前不提供，交既有逻辑。
/// </summary>
internal sealed class HeuristicWakuuBrain : IWakuuCombatBrain
{
    public string Id => "heuristic";

    public bool IsAvailable => true;

    public bool TryDecideNext(in WakuuDecisionContext ctx, out WakuuPlannedAction action)
    {
        // 原逻辑：PileType.Hand.GetPile(owner).Cards.FirstOrDefault(candidate => candidate.CanPlay())
        // 2026-11-10：敌方全部【无实体】（伤害被压成 1/段）时，攻击牌几乎只值 1 点
        // ⇒ 先找非攻击牌（格挡/铺能力/抽牌），没有才回到"最左可打牌"。除此之外行为零变化。
        // r421：敌方全部**免疫伤害**（无限血 / 护壳耗尽，本回合恒 0）时连"补刀兜底"都不要 ——
        // 只剩攻击牌就当无牌可出（结束回合），别把能量白扔在打不动的目标上。
        // ⚠ 判据与 HasHostedPlayableCards 共用（WakuuEnemyTargeting.ShouldSkipHostedAttack），
        //   否则"大脑不出牌 / 收口认为有牌"会互相打架（r422 实机死锁）。
        bool immune = WakuuEnemyTargeting.AreAllHittableEnemiesDamageImmune(ctx.Combat);
        bool wasted = AllHittableEnemiesIntangible(ctx.Combat);

        // 2026-12-18 用户口径①：【华丽收场】此刻能打出（抽牌堆为空）+ 场上有能正常掉血的敌人 ⇒
        // **直接先打**，免得先打别的牌抽了牌（抽牌堆被弃牌堆洗回）导致之后打不出来。
        CardModel? grandFinale = FindGrandFinalePriority(ctx.Hand, ctx.Wakuu, ctx.Combat);
        if (grandFinale != null)
        {
            Creature? finaleTarget = ResolveTarget(grandFinale, ctx.Combat, ctx.Wakuu);
            action = new WakuuPlannedAction(
                WakuuActionKind.PlayCard, grandFinale, finaleTarget, null, 0,
                $"heuristic-grand-finale-first:{grandFinale.Id}", confident: true);
            return true;
        }

        // lambda 不能捕获 `in ctx`（编译期拒绝），先把归属者取出来。
        Player ownerForFilter = ctx.Wakuu;
        CardModel? card = wasted
            ? ctx.Hand.FirstOrDefault((candidate) => candidate.CanPlay()
                    && candidate.Type != CardType.Attack
                    && !WakuuEnemyTargeting.ShouldSkipHostedAttack(ownerForFilter, candidate, immune))
              ?? ctx.Hand.FirstOrDefault((candidate) => candidate.CanPlay()
                    && !WakuuEnemyTargeting.ShouldSkipHostedAttack(ownerForFilter, candidate, immune))
            : ctx.Hand.FirstOrDefault((candidate) => candidate.CanPlay()
                    && !WakuuEnemyTargeting.ShouldSkipHostedAttack(ownerForFilter, candidate, immune));
        if (card != null)
        {
            Creature? target = ResolveTarget(card, ctx.Combat, ctx.Wakuu);
            string noTargetTag = target == null && card.Type == CardType.Attack && card.TargetType == TargetType.AnyEnemy
                ? ":no-damageable-target"
                : string.Empty;
            action = new WakuuPlannedAction(
                WakuuActionKind.PlayCard, card, target, null, 0,
                $"heuristic-first-playable:{card.Id}{noTargetTag}", confident: true);
            return true;
        }

        action = new WakuuPlannedAction(
            WakuuActionKind.EndTurn, null, null, null, 0,
            "heuristic-no-playable-card", confident: true);
        return true;
    }

    public bool TryPlanTurn(in WakuuDecisionContext ctx, out IReadOnlyList<WakuuPlannedAction> plan, out string planFingerprint)
    {
        // 快路径模式：不提供整回合计划（将来异步求解器走这里）。
        plan = System.Array.Empty<WakuuPlannedAction>();
        planFingerprint = string.Empty;
        return false;
    }

    public bool TryAnswerCardChoice(in WakuuDecisionContext ctx, IReadOnlyList<CardModel> options, int minSelect, int maxSelect, out IReadOnlyList<CardModel> chosen)
    {
        // 交既有选择器策略（LocalWakuuStrategySelector 等），本大脑不参与选牌。
        chosen = System.Array.Empty<CardModel>();
        return false;
    }

    public void OnCombatBegin(Player wakuu)
    {
    }

    public void OnTurnBegin(in WakuuDecisionContext ctx)
    {
    }

    public void OnCombatEnd()
    {
    }

    /// <summary>
    /// 所有可打击敌人是否都处于"打上去白打"状态：无实体（伤害压成 1）或无限血/护壳耗尽（本回合 0 伤害）。
    /// 空场返回 false（空场不靠这条判断，敌方目标牌另有"没有敌人"口径）。
    /// </summary>
    private static bool AllHittableEnemiesIntangible(ICombatState combatState)
    {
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
                if (!WakuuEnemyTargeting.IsAttackWasted(enemy))
                {
                    return false;
                }
            }

            return any;
        }
        catch
        {
            return false; // 读不到就当"没有无实体"，保持既有行为
        }
    }

    /// <summary>
    /// 目标解析（原 LocalWakuuRelicRuntime.ResolveTarget 原样搬移）：
    /// AnyEnemy→**本回合被【你攻】点名的敌人**（还活着且还能打时）→ 否则第一个可打敌人；
    /// AnyAlly→存活真我队友中随机；AnyPlayer→自己；其余→null。
    ///
    /// r421：攻击牌跳过"无限血 / 护壳已耗尽"的敌人（本回合打上去是 0 伤害）；
    /// 一个可伤害目标都没有时返回 null，交给出牌循环按 r261 口径放弃这张。
    ///
    /// 2026-12-18：选目标前按候选集同一份条件过滤 —— 目标受限牌（咕嘟冒泡要中毒敌人 / 审判要血量达标 /
    /// 钉刺·回收·拔根·角力要扎穿 / 计算伤害牌要对该目标算出 &gt;0）与「给队友斩杀牌留血」避开被保留目标。
    /// </summary>
    private static Creature? ResolveTarget(CardModel card, ICombatState combatState, Player owner)
    {
        WakuuKillReservation reservation = WakuuConditionalPlay.CaptureKillReservationForDecision(owner, combatState);
        return card.TargetType switch
        {
            // consumer=owner：临时席位（战神）命中集火时由登记处打一条 R13 自证锚点（见 TryGetFocus）。
            TargetType.AnyEnemy => ResolveEnemyTarget(card, combatState, owner, reservation),
            TargetType.AnyAlly => ResolveAnyAllyTarget(card, combatState, owner),
            TargetType.AnyPlayer => owner.Creature,
            _ => null
        };
    }

    private static CardModel? FindGrandFinalePriority(IReadOnlyList<CardModel> hand, Player owner, ICombatState combatState)
    {
        foreach (CardModel candidate in hand)
        {
            if (candidate != null
                && candidate.CanPlay()
                && WakuuConditionalPlay.IsGrandFinalePriority(candidate, owner, combatState))
            {
                return candidate;
            }
        }

        return null;
    }

    private static Creature? ResolveEnemyTarget(
        CardModel card,
        ICombatState combatState,
        Player owner,
        WakuuKillReservation reservation)
    {
        if (card.Type != CardType.Attack)
        {
            // 需要指向敌人的技能（上虚弱/易伤等）：目标照旧，不受"打不上伤害"限制；
            // 但有目标条件 / 留血条件时按同一份过滤（无满足目标 ⇒ 返回 null 交给出牌循环放弃）。
            List<Creature> skillCandidates = combatState.HittableEnemies
                .Where((enemy) => enemy != null && enemy.IsAlive)
                .ToList();
            skillCandidates = WakuuConditionalPlay.FilterEnemyTargetsForHostedPlay(
                skillCandidates, card, owner, reservation);
            if (skillCandidates.Count == 0)
            {
                return null;
            }

            return WakuuDaddyCombatState.TryGetFocus(skillCandidates, owner)
                ?? skillCandidates[0];
        }

        List<Creature> damageable = combatState.HittableEnemies
            .Where((enemy) => enemy != null && enemy.IsAlive && !WakuuEnemyTargeting.IsDamageImmune(enemy))
            .ToList();

        // r423：全部免疫时**纯伤害攻击**没有合法目标（放弃这张）；带特效的攻击照样可以打。
        if (damageable.Count == 0 && WakuuEnemyTargeting.IsPureDamageAttack(card))
        {
            return null;
        }

        List<Creature> enemies = damageable.Count > 0
            ? damageable
            : combatState.HittableEnemies.Where((enemy) => enemy != null && enemy.IsAlive).ToList();
        enemies = WakuuConditionalPlay.FilterEnemyTargetsForHostedPlay(enemies, card, owner, reservation);
        if (enemies.Count == 0)
        {
            return null; // 空场 / 目标条件不满足 / 打了会抢队友斩杀（交给出牌循环放弃这张）
        }

        return WakuuDaddyCombatState.TryGetFocus(enemies, owner) ?? enemies[0];
    }

    /// <summary>
    /// AnyAlly：存活真我队友中随机（沿用原逻辑）；2026-12-18 起只从满足这张牌盟友条件者里挑
    /// （【模仿】这类按目标格挡计算的牌要求目标自己有格挡）。一个满足的都没有 ⇒ null（放弃这张）。
    /// </summary>
    private static Creature? ResolveAnyAllyTarget(CardModel card, ICombatState combatState, Player owner)
    {
        List<Creature> allies = new();
        foreach (Creature? creature in combatState.Allies)
        {
            if (creature == null
                || !creature.IsAlive
                || !creature.IsPlayer
                || ReferenceEquals(creature, owner.Creature))
            {
                continue;
            }

            if (!WakuuConditionalPlay.IsAllyEligibleTarget(card, creature))
            {
                continue;
            }

            allies.Add(creature);
        }

        return allies.Count == 0
            ? null
            : owner.RunState.Rng.CombatTargets.NextItem(allies);
    }
}

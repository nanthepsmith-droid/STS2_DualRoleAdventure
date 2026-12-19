using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 启发式评分大脑（<c>vakuuBrain=scored</c>）—— 可行性分析 §18.2「Phase 5：轻量启发式评分 + 目标选择升级」
/// 的落地，§21.6 已把 Phase 5 明确收缩为「接口 + 轻量启发式评分 + 目标选择升级」（不引入外部求解器）。
///
/// 与 <see cref="HeuristicWakuuBrain"/> 的关系：那个是「最左可打牌」的原逻辑，**默认档、行为零变化**；
/// 本实现只在配置里显式把 `vakuuBrain` 切到 `scored` 时生效（设置页「战斗决策大脑」行，默认启发式）。
///
/// 评分与排序规则全在纯逻辑 <see cref="WakuuCardScoring"/> 里（可单测）；目标选择在
/// <see cref="WakuuTargetPicking"/> 里（可单测）。本文件只做「游戏模型 → 纯逻辑标量」的映射。
///
/// ⚠ 已知取舍（每条都有出处，不是临场发明）：
/// 1. **致死线是硬门槛**（§21.4.2 #4）：不格挡会被打死且手上有格挡牌时，只在格挡牌里选，
///    不让"高基础分的攻击牌"把救命牌挤掉（线性总分的已知缺陷由这条兜住）；
/// 2. **伤害/格挡是粗估**（§18.2.4 的精度取舍）：卡面基础值（含附魔）+ 力量/敏捷，不含易伤/虚弱等
///    Hook 修正；只求区分"该打攻击还是该格挡"的粗粒度决策；
/// 3. **阵容中途变化 / 局内生成卡的入场联动**（§21.4.2 #2/#3）不在本期范围 —— 目标选择每轮现读
///    `HittableEnemies`，能跟上"敌人变多/变少"，但不会为新增单位重算计划（本期本来也没有跨轮计划）；
/// 4. **异常一律降级**：任何估算/评分异常都退回"最左可打牌"，保证评分出问题永远不会变成瓦库不出牌。
/// </summary>
internal sealed class ScoredWakuuBrain : IWakuuCombatBrain
{
    /// <summary>群攻未选锚点的去重键（`席位:回合:敌人数`），战斗结束清空。</summary>
    private static readonly HashSet<string> _aoeChoiceLogged = new(StringComparer.Ordinal);

    public string Id => "scored";

    public bool IsAvailable => true;

    public bool TryDecideNext(in WakuuDecisionContext ctx, out WakuuPlannedAction action)
    {
        // 降级路径（catch 之后）也会用到它 ⇒ 提到 try 外面声明。
        WakuuKillReservation reservation = WakuuKillReservation.Inactive;
        try
        {
            // 注意：这里的循环刻意不用 LINQ —— ctx 是 `in` 参数，lambda 捕获 in 参数会被编译期拒绝。
            List<CardModel> playable = new();
            foreach (CardModel card in ctx.Hand)
            {
                if (card.CanPlay())
                {
                    playable.Add(card);
                }
            }

            if (playable.Count == 0)
            {
                action = EndTurn();
                return true;
            }

            // M1 知识层：对本回合手牌做**只读**抽样（不改决策、不写游戏状态），
            // 只打 `[瓦库评价]` 诊断日志；刻意只在评分档接入，保证默认（启发式）档日志逐字不变。
            WakuuKnowledgeSampler.ObserveHand(ctx.Hand, ctx.Wakuu, "scored-brain");

            // 2026-12-18 用户口径①：【华丽收场】此刻能打出（抽牌堆为空）+ 场上有能正常掉血的敌人 ⇒
            // 直接先打（先打别的牌一旦抽牌会把弃牌堆洗回抽牌堆 ⇒ 【华丽收场】就打不出了）。
            // 放在免伤 / 留能量 / 评分之前：这一条是"过时不候"的硬优先。
            reservation = WakuuConditionalPlay.CaptureKillReservationForDecision(ctx.Wakuu, ctx.Combat);
            CardModel? grandFinale = FindGrandFinalePriority(playable, ctx);
            if (grandFinale != null)
            {
                Creature? grandFinaleTarget = ResolveTarget(grandFinale, ctx, reservation);
                action = new WakuuPlannedAction(
                    WakuuActionKind.PlayCard,
                    grandFinale,
                    grandFinaleTarget,
                    null,
                    0,
                    $"scored:grand-finale-first:{grandFinale.Id}",
                    confident: true);
                return true;
            }

            WakuuScoreSituation situation = DescribeSituation(ctx);

            // r421/r423：敌方全部免疫伤害（无限血 / 护壳耗尽）时，**纯伤害攻击**打上去 0 伤害 0 效果，
            // 直接从候选里剔除（只留技能/能力/带特效的攻击）。带特效的攻击由评分降一部分（-10），照常打。
            // ⚠ 判据必须与 HasHostedPlayableCards 共用（WakuuEnemyTargeting.ShouldSkipHostedAttack），
            //   否则"大脑不出牌 / 收口认为有牌"会互相打架 ⇒ 回合收不了、看门狗空转（r422 实机）。
            if (situation.AllEnemiesDamageImmune)
            {
                // lambda 不能捕获 `in ctx`（编译期拒绝），先把归属者取出来。
                Player ownerForFilter = ctx.Wakuu;
                playable.RemoveAll(card => WakuuEnemyTargeting.ShouldSkipHostedAttack(
                    ownerForFilter, card, allHittableEnemiesDamageImmune: true));
                if (playable.Count == 0)
                {
                    action = EndTurn();
                    return true;
                }
            }

            // 2026-12-01 用户口径：有【冰淇淋】/【佩尔之泪】时**别为了花能量而打牌** ——
            // 冰淇淋把剩余能量留到下一回合、佩尔之泪给"带着剩余能量结束回合"下回合 +2，
            // 所以"零价值的一张牌"实际是在拿下一回合的资源换现在的空气。
            // ⚠ 与 `HasHostedPlayableCards` 共用同一份判据（WakuuCardValue.ShouldHold），
            //   否则又是 r422 那种"大脑不打 / 收口说还有牌"的死循环。
            WakuuHoldSituation hold = WakuuCardValue.DescribeHoldSituation(ctx.Wakuu, ctx.Combat);
            if (hold.Retention != WakuuEnergyRetention.None)
            {
                Player ownerForHold = ctx.Wakuu;
                // 逐张留一条名字 + 原因：实机判读"要不要留"时，光看"跳过=N张"没法判断规则是不是过激。
                List<string> heldCards = new();
                int heldCount = playable.RemoveAll(card =>
                {
                    WakuuHoldCard holdCard = WakuuCardValue.DescribeHoldCard(card, ownerForHold, hold.Retention);
                    if (!WakuuCardValue.ShouldHold(in hold, in holdCard, out string holdReason))
                    {
                        return false;
                    }

                    heldCards.Add($"{card.Id.Entry}({holdReason})");
                    return true;
                });
                if (heldCount > 0)
                {
                    LocalMultiControlLogger.Info(
                        $"瓦库保留能量: player={ctx.Wakuu.NetId}, round={ctx.TurnNumber}, energy={ctx.Energy}, "
                        + $"跳过={heldCount}张[{string.Join(", ", heldCards)}], 仍可打={playable.Count}, 来源={hold.Retention}");
                }

                if (playable.Count == 0)
                {
                    action = new WakuuPlannedAction(
                        WakuuActionKind.EndTurn, null, null, null, 0, "scored-hold-energy", confident: true);
                    return true;
                }
            }

            // r453 方案 A1：**先给每张牌选目标，再按该目标身上的易伤估伤害** ——
            // 同一张牌打"有易伤的目标"实际伤害 ×1.5，用同一个数字套所有目标会漏掉"现在其实能斩杀"的机会。
            List<WakuuScoreInput> inputs = new(playable.Count);
            List<Creature?> targets = new(playable.Count);
            foreach (CardModel card in playable)
            {
                Creature? cardTarget = ResolveTarget(card, ctx, reservation);
                targets.Add(cardTarget);
                inputs.Add(Describe(card, ctx, situation.AllEnemiesIntangible, situation.BlockAmplified, cardTarget));
            }
            int index = WakuuCardScoring.PickBestIndex(inputs, situation);
            if (index >= 0 && index < playable.Count)
            {
                CardModel card = playable[index];
                int score = WakuuCardScoring.Score(inputs[index], situation);
                // 无实体时在锚点尾标 `:intangible` —— 判读"这轮为什么优先格挡/能力"时不用再猜
                string intangibleTag = situation.AllEnemiesIntangible ? ":intangible" : string.Empty;
                Creature? target = targets[index];
                // r421：攻击牌没有可伤害目标（全是无限血/护壳耗尽）⇒ 出牌循环会放弃这张；
                // 在 reason 里点名，日志上不必再猜"为什么 target 是空"。
                string noTargetTag = target == null && card.Type == CardType.Attack && card.TargetType == TargetType.AnyEnemy
                    ? ":no-damageable-target"
                    : string.Empty;
                // 2026-12-02 C：把"主宰挑中的目标身上原有几层易伤"写进 reason —— 实机验收时
                // 直接看这一条就知道专属目标规则有没有生效（不用再反推目标是谁）。
                string dominateTag = WakuuCardValue.IsDominate(card) && target != null
                    ? $":dominate-vuln={target.GetPowerAmount<VulnerablePower>()}"
                    : string.Empty;
                // 2026-12-02 B：吃扎穿的牌到底有没有指到"被自己扎穿"的目标 —— 实机验收只看这一条。
                string impaleTag = WakuuCardValue.HasImpaleBenefit(card)
                    && target != null
                    && WakuuCardValue.DescribeImpaleWeight(card, target, ctx.Wakuu) >= 0
                        ? ":impale-target"
                        : string.Empty;
                // r453 方案 A1：把"这轮伤害/格挡为什么和卡面值不一样"写进锚点 ——
                // 实机验收直接看 `:vuln` / `:weak` / `:frail` 有没有在预期回合出现。
                bool isAttackCard = card.Type == CardType.Attack;
                string vulnerableTag = isAttackCard && WakuuCardValue.IsVulnerable(target) ? ":vuln" : string.Empty;
                string weakTag = isAttackCard && WakuuCardValue.IsAttackerWeak(ctx.Wakuu) ? ":weak" : string.Empty;
                string frailTag = card.GainsBlock && WakuuCardValue.IsFrail(ctx.Wakuu) ? ":frail" : string.Empty;
                action = new WakuuPlannedAction(
                    WakuuActionKind.PlayCard,
                    card,
                    target,
                    null,
                    0,
                    $"scored:score={score}:{card.Id}{intangibleTag}{noTargetTag}{dominateTag}{impaleTag}{vulnerableTag}{weakTag}{frailTag}",
                    confident: true);

                // 2026-12-06 用户口径（群攻 vs 单体）：手上有群攻却没选它时留一条锚点，
                // 实机判读"群攻评分是不是还不够高"时直接看两边的分数（每席位/每回合/每个敌人数一条）。
                MaybeLogAoEChoice(ctx, playable, inputs, index, situation);
                return true;
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"瓦库评分大脑异常，本次降级为最左可打牌: {exception.Message}");
        }

        // 降级路径：与 HeuristicWakuuBrain 完全一致（最左可打牌 / 无牌可出即结束回合）。
        // ⚠ r204：**降级路径自身也必须兜住异常** —— 2026-10-03 实机就是这里栽的：
        // 上一段 catch 兜住了评分异常、打出"降级为最左可打牌"，但下面 ResolveTarget → EstimateDamage
        // 又抛了同一个 InvalidCastException（第三方卡 Repeat 类型不符），异常冒穿本方法
        // ⇒ 选择器作用域/出牌作用域以异常退出 ⇒ 看门狗重启失败 ⇒ 遗物反复闪 + 当回合不出牌。
        try
        {
            CardModel? fallback = ctx.Hand.FirstOrDefault(static card => card.CanPlay());
            if (fallback != null)
            {
                Creature? target = null;
                try
                {
                    target = ResolveTarget(fallback, ctx, reservation);
                }
                catch (Exception targetException)
                {
                    // 选目标失败不能连累出牌：按"无目标"出（与启发式档同形）。
                    LocalMultiControlLogger.Warn(
                        $"瓦库降级选目标异常，按无目标出牌: card={fallback.Id}, error={targetException.Message}");
                }

                action = new WakuuPlannedAction(
                    WakuuActionKind.PlayCard,
                    fallback,
                    target,
                    null,
                    0,
                    $"scored-fallback-first-playable:{fallback.Id}",
                    confident: true);
                return true;
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"瓦库降级路径异常，本次结束回合: {exception.Message}");
        }

        action = EndTurn();
        return true;
    }

    public bool TryPlanTurn(in WakuuDecisionContext ctx, out IReadOnlyList<WakuuPlannedAction> plan, out string planFingerprint)
    {
        // 快路径模式：不提供整回合计划（将来异步求解器走这里，见 21.3）。
        plan = Array.Empty<WakuuPlannedAction>();
        planFingerprint = string.Empty;
        return false;
    }

    public bool TryAnswerCardChoice(in WakuuDecisionContext ctx, IReadOnlyList<CardModel> options, int minSelect, int maxSelect, out IReadOnlyList<CardModel> chosen)
    {
        // 出牌派生的选牌仍交既有选择器策略（LocalWakuuStrategySelector 等），本大脑不参与。
        chosen = Array.Empty<CardModel>();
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
        _aoeChoiceLogged.Clear();
    }

    /// <summary>
    /// 群攻牌没被选中时的自证锚点（2026-12-06 用户口径）：把"最高分群攻"与"实际选中"的分数并排打出来，
    /// 供实机判断"群怪时群攻为什么输给单体牌"（是斩杀窗口 / 格挡翻倍 / 基础牌惩罚，还是群攻加分不够）。
    /// 每 `席位:回合:敌人数` 只打一条，避免每张牌刷屏。
    /// </summary>
    private static void MaybeLogAoEChoice(
        in WakuuDecisionContext ctx,
        List<CardModel> playable,
        List<WakuuScoreInput> inputs,
        int chosenIndex,
        WakuuScoreSituation situation)
    {
        if (situation.EnemyCount < 2
            || chosenIndex < 0
            || chosenIndex >= inputs.Count
            || inputs[chosenIndex].TargetKind == WakuuScoreTargetKind.AllEnemies)
        {
            return;
        }

        int bestAoEIndex = -1;
        int bestAoEScore = int.MinValue;
        for (int i = 0; i < inputs.Count; i++)
        {
            if (inputs[i].TargetKind != WakuuScoreTargetKind.AllEnemies)
            {
                continue;
            }

            int score = WakuuCardScoring.Score(inputs[i], situation);
            if (score > bestAoEScore)
            {
                bestAoEScore = score;
                bestAoEIndex = i;
            }
        }

        if (bestAoEIndex < 0)
        {
            return;
        }

        // 键里带战斗实例：跨战斗同回合/同敌人数不会互相压制（本 HashSet 只在进程内存在，
        // 加个上限兜住长会话的内存）。
        if (_aoeChoiceLogged.Count > 512)
        {
            _aoeChoiceLogged.Clear();
        }

        string key = $"{ctx.Combat.GetHashCode()}:{ctx.Wakuu.NetId}:{ctx.TurnNumber}:{situation.EnemyCount}";
        if (!_aoeChoiceLogged.Add(key))
        {
            return;
        }

        // X 费牌可能被"最后打"规则挡掉（2026-12-06 起群怪时的群攻 X 费牌已放行）—— 标出来，
        // 判读时不要把"X 费延后"误认成"群攻评分不够"。
        string xCostTag = inputs[bestAoEIndex].IsXCost ? "(X费)" : string.Empty;
        LocalMultiControlLogger.Info(
            $"瓦库群攻未选（群攻分数低于当前选择，供调参）: player={ctx.Wakuu.NetId}, round={ctx.TurnNumber}, "
            + $"敌人={situation.EnemyCount}, 群攻=[{playable[bestAoEIndex].Id.Entry}{xCostTag}:{bestAoEScore}], "
            + $"选中=[{playable[chosenIndex].Id.Entry}:{WakuuCardScoring.Score(inputs[chosenIndex], situation)}]");
    }

    private static WakuuPlannedAction EndTurn()
    {
        return new WakuuPlannedAction(WakuuActionKind.EndTurn, null, null, null, 0, "scored-no-playable-card", confident: true);
    }

    // ------------------------------------------------------------------
    // 游戏模型 → 纯逻辑标量
    // ------------------------------------------------------------------

    private static WakuuScoreSituation DescribeSituation(in WakuuDecisionContext ctx)
    {
        List<Creature> enemies = ctx.Combat.HittableEnemies.ToList();

        // r421：只有"打得上伤害"的敌人才参与击杀窗口与最薄血目标。
        // 无实体（每段 1 点）与"无限血 / 护壳已耗尽"的敌人都属于打上去白打 —— 把它们算进来会让
        // 大脑为了一个根本打不动的目标反复出攻击牌（实机：ABOUT_TO_BLOW 后还在打瀑布巨人）。
        int weakestEffectiveHp = -1;
        bool allAttackWasted = enemies.Count > 0;
        bool allDamageImmune = enemies.Count > 0;
        foreach (Creature enemy in enemies)
        {
            if (WakuuEnemyTargeting.IsDamageImmune(enemy))
            {
                continue; // 本回合 0 伤害：不参与击杀窗口，也不给攻击牌任何价值
            }

            allDamageImmune = false;
            if (!WakuuEnemyTargeting.IsIntangible(enemy))
            {
                allAttackWasted = false;
            }

            // 无实体仍按"1 点/段"参与击杀窗口（补刀还有意义），所以放在这里统一取最薄血。
            // 2026-12-19：有效血量 = 当前血 + 格挡（原版先扣格挡再扣血；旧口径 血 - 格挡 会高估可斩杀性）。
            int effective = WakuuCardValue.EffectiveHpOf(enemy);
            if (weakestEffectiveHp < 0 || effective < weakestEffectiveHp)
            {
                weakestEffectiveHp = effective;
            }
        }

        Creature self = ctx.Wakuu.Creature;

        // 致死线（与 `HasHostedPlayableCards` / 留牌判据同源）：预估来袭伤害足以打穿「当前血 + 格挡」。
        bool lethal = WakuuCardValue.IsLethalDanger(ctx.Wakuu, ctx.Combat);

        // 2026-12-01：斩杀收益牌只在"能斩杀**非爪牙**敌人"时加分。
        // 爪牙（IsSecondaryEnemy）会跟着主敌人一起死，为它交掉狂宴/狩猎/贪婪之手是亏的。
        // 2026-12-05：与留牌判据共用同一份取数（`DescribeKillBonusTargetEffectiveHp`）。
        int killBonusTargetHp = WakuuCardValue.DescribeKillBonusTargetEffectiveHp(ctx.Combat);

        // 2026-12-02 B：场上"被**本席位自己的**箭扎穿"的敌人数量 —— 吃扎穿的牌（BowSmack / Recall /
        // EpicRetrieval …）只有这时才有额外收益；别的席位的箭拔不回来，所以按"谁的箭"判。
        int impaledByOwner = 0;
        foreach (Creature enemy in enemies)
        {
            try
            {
                if (ArrowCmd.CreatureIsImpaledByPlayersArrow(enemy, ctx.Wakuu))
                {
                    impaledByOwner++;
                }
            }
            catch
            {
                // 第三方 Power 读取异常 ⇒ 不把这只算成被扎穿（宁可少加分，不要让出牌链崩）。
            }
        }

        return new WakuuScoreSituation(
            playerHp: self.CurrentHp,
            playerMaxHp: self.MaxHp,
            energy: ctx.Energy,
            turnNumber: ctx.TurnNumber,
            enemyCount: enemies.Count,
            weakestEnemyEffectiveHp: weakestEffectiveHp,
            lethalDanger: lethal,
            // 语义沿用既有字段：这里 = "对任何敌人都打不出有效攻击"（无实体 ∪ 无限血/护壳耗尽），
            // 评分里只用于压攻击牌（-25、不给补刀加分）。
            allEnemiesIntangible: allAttackWasted,
            allEnemiesDamageImmune: allDamageImmune,
            // 格挡翻倍时按格挡量排序（用户口径：别把翻倍浪费在小格挡上）。
            blockAmplified: WakuuCardValue.IsBlockAmplified(ctx.Wakuu),
            killBonusTargetEffectiveHp: killBonusTargetHp,
            impaledByOwnerEnemyCount: impaledByOwner,
            // 2026-12-06 用户口径：有活力时优先多段攻击；钢笔尖蓄满时把这下交给伤害最高的攻击牌。
            vigorAmount: WakuuCardValue.GetVigorAmount(ctx.Wakuu),
            penNibPrimed: WakuuCardValue.IsPenNibPrimed(ctx.Wakuu));
    }

    private static WakuuScoreInput Describe(CardModel card, in WakuuDecisionContext ctx, bool enemiesIntangible, bool blockAmplified, Creature? target)
    {
        WakuuScoreKeywords keywords = WakuuScoreKeywords.None;
        IReadOnlySet<CardKeyword> applied = card.Keywords;
        if (applied.Contains(CardKeyword.Exhaust))
        {
            keywords |= WakuuScoreKeywords.Exhaust;
        }

        // 变化牌（2026-11-23）：变化成**指定**一张牌 ≈ 这张牌已经被消耗 ⇒ 按消耗牌处理（评分 -5），
        // 随机变化（同角色）不打标记。不另造评分，只在这里 OR 上既有语义位（口径见
        // WakuuTransformReplacementRegistry / WakuuTransformReplacementRecordPatch）。
        if (WakuuTransformReplacementRegistry.IsFixedReplacementResult(card))
        {
            keywords |= WakuuScoreKeywords.Exhaust;
        }

        if (applied.Contains(CardKeyword.Ethereal))
        {
            keywords |= WakuuScoreKeywords.Ethereal;
        }

        if (applied.Contains(CardKeyword.Retain))
        {
            keywords |= WakuuScoreKeywords.Retain;
        }

        WakuuBlockEstimate blockEstimate = WakuuCardValue.EstimateBlockDetailed(card, ctx.Wakuu);
        int estimatedBlock = blockEstimate.Block;

        // 格挡翻倍生效 ⇒ 按"翻倍后"的格挡量比较（只影响排序，实际结算由原版遗物/Power 决定）。
        // 2026-12-19：原版 `Hook.ModifyBlock` 已经包含 PaelsLegion / Vambrace / 【不动】/ Shadowmeld 的
        // 翻倍乘法修正；只有回退到旧公式时没含翻倍，才在这里补，避免与 Hook 双算成 4 倍。
        if (blockAmplified && estimatedBlock > 0 && !blockEstimate.UsedVanilla)
        {
            estimatedBlock *= 2;
        }

        // 2026-12-19：伤害与段数走同一份原版 Hook 估值（覆盖 CalculatedDamage / OstyDamage / HitCount /
        // CalculatedHits 与全部修正 Hook）；段数不再只认 Repeat，`hitCount` 供活力多段加分使用。
        WakuuDamageEstimate damageEstimate = WakuuCardValue.EstimateDamageDetailed(card, ctx.Wakuu, enemiesIntangible, target);
        int hitCount = damageEstimate.Hits;
        if (hitCount <= 0)
        {
            // 没有标准伤害变量的牌（技能等）沿用旧口径读 Repeat（通常 1 段）。
            hitCount = WakuuVarMath.RepeatOrDefault(
                WakuuCardVarReader.TryReadInt(card, "Repeat", out int repeatForScoring),
                repeatForScoring);
        }

        return new WakuuScoreInput(
            kind: MapKind(card.Type),
            cost: card.EnergyCost.GetAmountToSpend(),
            isXCost: card.EnergyCost.CostsX,
            gainsBlock: card.GainsBlock,
            keywords: keywords,
            targetKind: MapTargetKind(card.TargetType),
            // r453：伤害按**打算打的目标**算（目标带易伤 ⇒ ×1.5；自己带虚弱 ⇒ ×0.75）。
            estimatedDamage: damageEstimate.TotalDamage,
            estimatedBlock: estimatedBlock,
            rarity: MapRarity(card.Rarity),
            // r423：攻击牌是否带"伤害以外的效果"（抽牌 / 上状态 / 格挡 / 资源）——
            // 决定免伤敌人面前的降分档位：纯伤害几乎清零，带特效只降一部分。
            hasNonDamageEffect: card.Type == CardType.Attack && !WakuuEnemyTargeting.IsPureDamageAttack(card),
            // 2026-12-01：狂宴 / 狩猎 / 贪婪之手这类"斩杀有额外收益"的牌，能斩杀主敌人时优先。
            hasKillBonus: WakuuCardValue.HasKillBonus(card),
            // 2026-12-02 B：吃扎穿的牌（BowSmack / Recall / EpicRetrieval …）在场上有自己的箭时优先。
            hasImpaleBonus: WakuuCardValue.HasImpaleBenefit(card),
            // 2026-12-06：段数（Repeat / HitCount / CalculatedHits，缺省 1 段）—— 有活力时多段牌吃多份。
            hitCount: hitCount);
    }

    private static WakuuScoreCardKind MapKind(CardType type)
    {
        return type switch
        {
            CardType.Attack => WakuuScoreCardKind.Attack,
            CardType.Skill => WakuuScoreCardKind.Skill,
            CardType.Power => WakuuScoreCardKind.Power,
            _ => WakuuScoreCardKind.Other,
        };
    }

    private static WakuuScoreTargetKind MapTargetKind(TargetType type)
    {
        return type switch
        {
            TargetType.Self => WakuuScoreTargetKind.Self,
            TargetType.AnyEnemy => WakuuScoreTargetKind.AnyEnemy,
            TargetType.AllEnemies => WakuuScoreTargetKind.AllEnemies,
            TargetType.AnyPlayer => WakuuScoreTargetKind.AnyPlayer,
            TargetType.AnyAlly => WakuuScoreTargetKind.AnyAlly,
            TargetType.AllAllies => WakuuScoreTargetKind.AllAllies,
            TargetType.None => WakuuScoreTargetKind.None,
            _ => WakuuScoreTargetKind.Other,
        };
    }

    /// <summary>
    /// 稀有度映射（2026-11-30）：只用于把"基础牌"降一档 —— 打击/防御是卡组填充物，
    /// 不该靠"同分取最左"压过武装这类更强的牌。其它档位不额外加减分（保持既有量级）。
    /// </summary>
    private static WakuuScoreRarity MapRarity(CardRarity rarity)
    {
        return rarity switch
        {
            CardRarity.Basic => WakuuScoreRarity.Basic,
            CardRarity.Common => WakuuScoreRarity.Common,
            CardRarity.Uncommon => WakuuScoreRarity.Uncommon,
            CardRarity.Rare => WakuuScoreRarity.Rare,
            CardRarity.None => WakuuScoreRarity.Unknown,
            _ => WakuuScoreRarity.Other,
        };
    }

    // 卡面伤害/格挡的粗估已收敛到 WakuuCardValue（与 HasHostedPlayableCards 共用同一份取数）。

    // ------------------------------------------------------------------
    // 目标选择（§18.2.6）
    // ------------------------------------------------------------------

    private static CardModel? FindGrandFinalePriority(List<CardModel> playable, in WakuuDecisionContext ctx)
    {
        foreach (CardModel card in playable)
        {
            if (WakuuConditionalPlay.IsGrandFinalePriority(card, ctx.Wakuu, ctx.Combat))
            {
                return card;
            }
        }

        return null;
    }

    private static Creature? ResolveTarget(
        CardModel card,
        in WakuuDecisionContext ctx,
        WakuuKillReservation reservation)
    {
        return card.TargetType switch
        {
            TargetType.AnyEnemy => ResolveBestEnemyTarget(card, ctx, reservation),
            TargetType.AnyAlly => ResolveBestAllyTarget(card, ctx),
            TargetType.AnyPlayer => ctx.Wakuu.Creature,
            _ => null,
        };
    }

    /// <summary>
    /// 可击杀优先 → 有效血量最低（§18.2.6）；不再像旧实现那样盲取"第一个可打敌人"。
    ///
    /// r421（2026-11-30 实机）：**攻击牌只在"能打得上伤害"的敌人里选目标**。
    /// 无限血（瀑布巨人 ABOUT_TO_BLOW）/ 护壳已耗尽（SkulkingColony）的敌人本回合伤害全部归零，
    /// 打它们纯属浪费；一个合法目标都没有时返回 null ⇒ 出牌循环按 r261 口径放弃这张、留手牌。
    /// 需要指向敌人的**技能**（上虚弱/易伤等）不受此限：优先挑可伤害目标，没有就退回全部敌人。
    /// </summary>
    private static Creature? ResolveBestEnemyTarget(
        CardModel card,
        in WakuuDecisionContext ctx,
        WakuuKillReservation reservation)
    {
        List<Creature> allEnemies = ctx.Combat.HittableEnemies.ToList();
        if (allEnemies.Count == 0)
        {
            return null;
        }

        bool isAttack = card.Type == CardType.Attack;
        List<Creature> damageable = allEnemies
            .Where((enemy) => !WakuuEnemyTargeting.IsDamageImmune(enemy))
            .ToList();

        // 攻击牌只看可伤害目标；全部免疫时**纯伤害攻击**放弃（r261 口径），
        // 但**带特效的攻击**（抽牌 / 上易伤虚弱 / 加格挡…）仍允许打：伤害虽然是 0，效果照样结算（r423）。
        List<Creature> enemies;
        if (isAttack)
        {
            if (damageable.Count > 0)
            {
                enemies = damageable;
            }
            else if (!WakuuEnemyTargeting.IsPureDamageAttack(card))
            {
                enemies = allEnemies;
            }
            else
            {
                return null;
            }
        }
        else
        {
            // 技能优先可伤害目标、没有才退回全部（保持"能给谁上状态就给谁"）。
            enemies = damageable
                .Concat(allEnemies.Where((enemy) => WakuuEnemyTargeting.IsDamageImmune(enemy)))
                .ToList();
        }

        // 2026-12-18：目标条件（咕嘟冒泡要中毒敌人 / 审判要血量达标 / 钉刺·回收·拔根·角力要扎穿 /
        // 计算伤害牌要对该目标算出 >0）与「给队友斩杀牌留血」避开被保留目标 —— 与候选集过滤同一份判据。
        enemies = WakuuConditionalPlay.FilterEnemyTargetsForHostedPlay(enemies, card, ctx.Wakuu, reservation);
        if (enemies.Count == 0)
        {
            return null; // 没有满足条件的目标（或只剩"打了会抢队友斩杀"的目标）⇒ 放弃这张
        }

        // ④ 瓦库的爹【你攻】：本回合被点名的集火目标优先 —— 本人手上那张牌打不打得动它不管，先集火
        // （目标已经死掉/不可打时 TryGetFocus 会返回 null，自然回落到评分选择）。
        // 传 ctx.Wakuu 作 consumer：临时席位（战神）命中集火时打一条 R13 自证锚点（见 TryGetFocus）。
        Creature? focus = WakuuDaddyCombatState.TryGetFocus(enemies, ctx.Wakuu);
        if (focus != null)
        {
            return focus;
        }

        List<int> effective = new(enemies.Count);
        foreach (Creature enemy in enemies)
        {
            // 2026-12-19：有效血量 = 当前血 + 格挡（原版先扣格挡再扣血）。
            effective.Add(WakuuCardValue.EffectiveHpOf(enemy));
        }

        // r453：**每个敌人一份伤害**（目标带易伤时 ×1.5）—— 同一个数字套所有敌人会漏掉"现在其实能斩杀"的目标。
        // 2026-12-19：走原版 Hook 管线估值（覆盖 CalculatedDamage / OstyDamage / HitCount / 全部修正 Hook）；
        // 整数比较认为"能斩杀"的候选再用原版试算（GetDamageResultsPreview）确认一次
        // （格挡吸收 / 重定向 / HP 损失修正），避免把实际打不死的目标当补刀目标。
        List<int> damages = new(enemies.Count);
        for (int i = 0; i < enemies.Count; i++)
        {
            Creature enemy = enemies[i];
            WakuuDamageEstimate estimate = WakuuCardValue.EstimateDamageDetailed(card, ctx.Wakuu, enemiesIntangible: false, enemy);
            int damage = estimate.TotalDamage;
            if (damage > 0
                && damage >= effective[i]
                && !WakuuCardValue.WouldKill(card, ctx.Wakuu, enemy, out _))
            {
                damage = Math.Max(0, effective[i] - 1);
            }

            damages.Add(damage);
        }

        // 2026-12-02 B：吃扎穿的牌优先指向"被自己箭扎穿"的敌人（Recall / Uproot / Wrest 拔箭回收，
        // BowSmack / KiHop / Nail 追加效果，EpicRetrieval 拔箭回能，WahHammer 伤害翻倍）。
        // 用户建议的先后：**能斩杀 &gt; 扎穿** ⇒ 只要这批候选里有能一击打死的目标，就走通用选目标（击杀优先）。
        if (WakuuCardValue.HasImpaleBenefit(card))
        {
            bool anyKillable = false;
            for (int i = 0; i < effective.Count; i++)
            {
                if (effective[i] <= damages[i])
                {
                    anyKillable = true;
                    break;
                }
            }

            if (!anyKillable)
            {
                List<int> impaleWeights = new(enemies.Count);
                foreach (Creature enemy in enemies)
                {
                    impaleWeights.Add(WakuuCardValue.DescribeImpaleWeight(card, enemy, ctx.Wakuu));
                }

                int impaledIndex = WakuuTargetPicking.PickImpaledTargetIndex(impaleWeights, effective);
                if (impaledIndex >= 0 && impaledIndex < enemies.Count)
                {
                    return enemies[impaledIndex];
                }
            }
        }

        // 2026-12-02 C：【主宰】按目标**当前**易伤层数挑收益最大的那个
        // （`Dominate.OnPlay` 先上 1 层易伤、再读目标易伤层数加力量 ⇒ 叠得越多，换到的力量越多）。
        // 放在"你攻集火"之后：真人点名的集火目标优先，不做越权改判。
        if (WakuuCardValue.IsDominate(card))
        {
            List<int> vulnerableStacks = new(enemies.Count);
            foreach (Creature enemy in enemies)
            {
                vulnerableStacks.Add(enemy.GetPowerAmount<VulnerablePower>());
            }

            int dominateIndex = WakuuTargetPicking.PickMaxStacksIndex(vulnerableStacks, effective);
            if (dominateIndex >= 0 && dominateIndex < enemies.Count)
            {
                return enemies[dominateIndex];
            }
        }

        int index = WakuuTargetPicking.PickEnemyIndex(effective, damages);
        return index >= 0 && index < enemies.Count ? enemies[index] : enemies[0];
    }

    /// <summary>队友增益优先给真人（瓦库是 AI 托管角色，增益给它不如给真人）。</summary>
    private static Creature? ResolveBestAllyTarget(CardModel card, in WakuuDecisionContext ctx)
    {
        Creature? firstAlive = null;
        Creature? firstHuman = null;
        foreach (Creature? ally in ctx.Combat.Allies)
        {
            if (ally == null || !ally.IsAlive || !ally.IsPlayer || ally.Player == null || ally == ctx.Wakuu.Creature)
            {
                continue;
            }

            // 2026-12-18：按目标条件过滤（【模仿】这类按目标格挡计算的牌要求目标自己有格挡）。
            if (!WakuuConditionalPlay.IsAllyEligibleTarget(card, ally))
            {
                continue;
            }

            firstAlive ??= ally;

            // 真人判据与全仓库同一来源（LocalSelfCoopContext.IsWakuuEnabled），不再用"随机队友"。
            if (!LocalSelfCoopContext.IsWakuuEnabled(ally.Player.NetId))
            {
                firstHuman ??= ally;
            }
        }

        return firstHuman ?? firstAlive;
    }
}

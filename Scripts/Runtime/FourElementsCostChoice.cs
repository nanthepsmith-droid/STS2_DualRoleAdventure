#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LocalMultiControl.Scripts.Models.Powers;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「四权之神」复活后的**代价三选一**（2026-12-04 用户口径：照原版**知识恶魔**的「求知之咒」，
/// 从 心灵腐化 / 懒惰 / 衰朽 里选一个）。
///
/// 实现方式 = **原样复用原版那三张 Status 卡**（`MindRot` / `Sloth` / `WasteAway`，都实现了
/// <see cref="KnowledgeDemon.IChoosable"/>，`OnChosen()` 会给自己挂上对应 Power）：
/// <code>
/// CombatState.CreateCard(原版卡, owner)  →  CardSelectCmd.FromChooseACardScreen(BlockingPlayerChoiceContext, …)
///   →  ((KnowledgeDemon.IChoosable)picked).OnChosen()   （心灵腐化=少抽 1 / 懒惰=每回合 3 张 / 衰朽=能量 -1）
/// </code>
///
/// 口径：
/// <list type="bullet">
/// <item>弹窗**只在有真人持有者时出现**（遗物只发真人席位）；瓦库托管的席位由既有
///   `CardSelectWakuuTurnStartAutoAnswerPatch` 自动作答；</item>
/// <item>**同一场战斗里再次复活不能选之前选过的代价** ⇒ 已选过的从选项里剔除
///   （记在 <see cref="FourElementsCloneFactory.ChosenCostsOf"/> / `MarkCostChosen`，换战斗清零）；</item>
/// <item>弹窗/作答失败时**兜底施加第一个还没选过的代价**（宁可代价照付，也不能"白复活"）。</item>
/// </list>
///
/// ⚠ 用 `BlockingPlayerChoiceContext` 是原版点名认可的用法：敌人回合的玩家选择要**卡住敌人回合**
/// 直到玩家选完（`BlockingPlayerChoiceContext` 的类注释里写的就是这个场景）。
/// </summary>
internal static class FourElementsCostChoice
{
    /// <summary>弹出三选一并施加所选代价；任何失败都只 WARN（不影响已经完成的保命回血）。</summary>
    internal static async Task ChooseAndApplyAsync(Player owner, string tag)
    {
        if (owner?.Creature == null)
        {
            return;
        }

        CombatState? state = owner.Creature.CombatState as CombatState;
        if (state == null)
        {
            return;
        }

        IReadOnlyCollection<FourElementsCostKind> chosen = FourElementsCloneFactory.ChosenCostsOf(state, owner.NetId);
        List<FourElementsCostKind> remaining = FourElementsPolicy.RemainingCosts(chosen);
        if (remaining.Count == 0)
        {
            LocalMultiControlLogger.Info(
                $"{tag} 复活代价三选一：三种代价本场都已选过，本次复活不再付代价: owner={owner.NetId}");
            return;
        }

        List<CardModel> options = new();
        try
        {
            foreach (FourElementsCostKind kind in remaining)
            {
                options.Add(state.CreateCard(CanonicalCard(kind), owner));
            }

            LocalMultiControlLogger.Info(
                $"{tag} 复活代价三选一（知识恶魔式）: owner={owner.NetId}, "
                + $"可选=[{string.Join(",", remaining.Select(DescribeCost))}], "
                + $"本场已选=[{string.Join(",", chosen.Select(DescribeCost))}]");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"{tag} 复活代价卡生成失败（改走兜底代价）: owner={owner.NetId}, error={exception.Message}");
            options.Clear();
        }

        CardModel? picked = null;
        if (options.Count > 0)
        {
            try
            {
                picked = await CardSelectCmd.FromChooseACardScreen(
                    new BlockingPlayerChoiceContext(), options, owner);
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn(
                    $"{tag} 复活代价弹窗失败（改走兜底代价）: owner={owner.NetId}, error={exception}");
            }
        }

        if (picked == null)
        {
            if (options.Count == 0)
            {
                // 连卡都建不出来 ⇒ 直接挂第一个还没选过的原版 Power，保证"复活一定有代价"。
                FourElementsCostKind fallbackKind = remaining[0];
                try
                {
                    await ApplyCostPowerAsync(state, owner, fallbackKind);
                    FourElementsCloneFactory.MarkCostChosen(state, owner.NetId, fallbackKind);
                    LocalMultiControlLogger.Info(
                        $"{tag} 复活代价改走直接挂 Power: owner={owner.NetId}, "
                        + $"cost={DescribeCost(fallbackKind)}");
                }
                catch (Exception fallbackException)
                {
                    LocalMultiControlLogger.Warn(
                        $"{tag} 复活代价兜底也失败（本次复活无代价）: owner={owner.NetId}, "
                        + $"cost={DescribeCost(fallbackKind)}, error={fallbackException.Message}");
                }

                return;
            }

            picked = options[0];
            LocalMultiControlLogger.Info(
                $"{tag} 复活代价未取到选择结果 ⇒ 兜底取第一个: owner={owner.NetId}, "
                + $"cost={DescribeCost(CostOf(picked))}");
        }

        FourElementsCostKind finalKind = CostOf(picked);
        try
        {
            if (picked is KnowledgeDemon.IChoosable choosable)
            {
                await choosable.OnChosen();
            }
            else
            {
                // 理论上不会走到：三张卡都是 IChoosable。留着是为了编译期之外的版本差异兜底。
                await ApplyCostPowerAsync(state, owner, finalKind);
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"{tag} 复活代价施加失败（改走直接挂 Power）: owner={owner.NetId}, "
                + $"cost={DescribeCost(finalKind)}, error={exception}");

            try
            {
                await ApplyCostPowerAsync(state, owner, finalKind);
            }
            catch (Exception fallbackException)
            {
                LocalMultiControlLogger.Warn(
                    $"{tag} 复活代价兜底也失败（本次复活无代价）: owner={owner.NetId}, "
                    + $"cost={DescribeCost(finalKind)}, error={fallbackException.Message}");
                return;
            }
        }

        FourElementsCloneFactory.MarkCostChosen(state, owner.NetId, finalKind);
        LocalMultiControlLogger.Info(
            $"{tag} 复活代价已生效: owner={owner.NetId}, cost={DescribeCost(finalKind)}, "
            + $"本场已选={FourElementsCloneFactory.ChosenCostsOf(state, owner.NetId).Count}/"
            + $"{FourElementsPolicy.CostOrder.Count}");
    }

    /// <summary>代价 → 原版 Status 卡（知识恶魔「求知之咒」用的就是这三张）。</summary>
    private static CardModel CanonicalCard(FourElementsCostKind kind)
    {
        return kind switch
        {
            FourElementsCostKind.MindRot => ModelDb.Card<MindRot>(),
            FourElementsCostKind.Sloth => ModelDb.Card<Sloth>(),
            _ => ModelDb.Card<WasteAway>(),
        };
    }

    /// <summary>选中的卡 → 代价类型（按实例类型判断，不依赖 id 字符串）。</summary>
    private static FourElementsCostKind CostOf(CardModel card)
    {
        return card switch
        {
            MindRot => FourElementsCostKind.MindRot,
            Sloth => FourElementsCostKind.Sloth,
            _ => FourElementsCostKind.WasteAway,
        };
    }

    /// <summary>兜底：跳过卡牌，直接按原版数值挂 Power（心灵腐化 1 / 懒惰 3 / 衰朽 1）。</summary>
    private static async Task ApplyCostPowerAsync(CombatState state, Player owner, FourElementsCostKind kind)
    {
        var creature = owner.Creature;
        var choiceContext = new ThrowingPlayerChoiceContext();
        switch (kind)
        {
            case FourElementsCostKind.MindRot:
                await PowerCmd.Apply<MindRotPower>(choiceContext, creature, 1m, creature, null);
                break;
            case FourElementsCostKind.Sloth:
                await PowerCmd.Apply<SlothPower>(choiceContext, creature, 3m, creature, null);
                break;
            default:
                await PowerCmd.Apply<WasteAwayPower>(choiceContext, creature, 1m, creature, null);
                break;
        }
    }

    /// <summary>日志用：代价名（与遗物描述一致）。</summary>
    internal static string DescribeCost(FourElementsCostKind kind)
    {
        return kind switch
        {
            FourElementsCostKind.MindRot => "心灵腐化（每回合少抽 1 张）",
            FourElementsCostKind.Sloth => "懒惰（每回合最多打 3 张）",
            _ => "衰朽（每回合能量 -1）",
        };
    }
}

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Cards;

namespace LocalMultiControl.Scripts.Models.Powers;

/// <summary>
/// 四色 buff · **喜**：每个回合开始，往这个分身自己的手牌里塞 1 张【喜悦】。
///
/// 先例 = 原版药水【幸福结晶】`CrystallineEuphoria.OnUse`：
/// `CombatState.CreateCard&lt;Joy&gt;(player)` + `CardPileCmd.AddGeneratedCardsToCombat(..., PileType.Hand, ...)`。
/// 【喜悦】是 0 费 Token 技能（+1 能量、抽 1、消耗），托管会自己打掉，不需要额外规则。
///
/// ⚠ **手牌上限 10**（原版 `CardPile.MaxCardsInHand`）：满了就不再塞（不挤掉别的手牌），并打一条锚点 ——
/// 否则"塞不进去"和"没触发"在日志里分不清。
/// </summary>
internal sealed class FourElementsJoyPower : PowerModel
{
    public override PowerType Type => PowerType.Buff;

    public override PowerStackType StackType => PowerStackType.Single;

    /// <summary>不可见（本项目没有 PCK，可见状态每次施加都会因加载图标资源在 godot.log 留引擎级 ERROR）。</summary>
    protected override bool IsVisibleInternal => false;

    public override bool ShouldPlayVfx => false;

    public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
    {
        if (player == null || Owner.Player == null || player.NetId != Owner.Player.NetId)
        {
            return;
        }

        try
        {
            MegaCrit.Sts2.Core.Combat.ICombatState? combatState = Owner.CombatState;
            if (combatState == null)
            {
                return;
            }

            int handCount = PileType.Hand.GetPile(player)?.Cards.Count ?? 0;
            if (!FourElementsPolicy.ShouldAddJoy(handCount))
            {
                LocalMultiControlLogger.Info(
                    $"[四权之神] 喜：手牌已满，本次不塞【喜悦】: seat={player.NetId}, 手牌={handCount}/{FourElementsPolicy.HandLimit}");
                return;
            }

            CardModel joy = combatState.CreateCard<Joy>(player);
            await CardPileCmd.AddGeneratedCardsToCombat(
                new List<CardModel> { joy }, PileType.Hand, player);

            LocalMultiControlLogger.Info(
                $"[四权之神] 喜：已塞入【喜悦】: seat={player.NetId}, round={combatState.RoundNumber}, "
                + $"手牌={handCount}→{handCount + FourElementsPolicy.JoyPerTurn}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"[四权之神] 喜：塞入【喜悦】失败（已忽略）: seat={player.NetId}, error={exception.Message}");
        }
    }
}

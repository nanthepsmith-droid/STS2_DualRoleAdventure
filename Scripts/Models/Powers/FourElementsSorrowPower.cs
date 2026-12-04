#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;

namespace LocalMultiControl.Scripts.Models.Powers;

/// <summary>
/// 四色 buff · **哀**：每个玩家侧回合结束时，把这个分身自己手牌里的**一张**变化成【悲伤】
/// （`SADNESS`：-1 费 Status、**不可打 + 保留**；可以再被选中变回悲伤 ⇒ 不会堵死手牌，用户 2026-12-03 已拍板）。
///
/// 选哪张 = **瓦库策略**（用户拍板）：`WakuuPriorityPicking` 的 **Transform 档**
/// （打击 → 防御 → 其余；诅咒/状态垫底）。只剩状态/诅咒时仍然会返回一张（兜底选第一张）——
/// 这正好实现"【悲伤】也能再变【悲伤】"。
///
/// 变化 API 照原版【极乐】`EcstasyPower` 的**反向**写法：
/// `CombatState.CreateCard&lt;Sadness&gt;(player)` + `CardCmd.Transform(new[]{ new CardTransformation(原, 新) }, null)`。
/// </summary>
internal sealed class FourElementsSorrowPower : PowerModel
{
    public override PowerType Type => PowerType.Buff;

    public override PowerStackType StackType => PowerStackType.Single;

    protected override bool IsVisibleInternal => false;

    public override bool ShouldPlayVfx => false;

    public override async Task BeforeSideTurnEnd(
        PlayerChoiceContext choiceContext,
        CombatSide side,
        IEnumerable<Creature> participants)
    {
        if (side != CombatSide.Player)
        {
            return;
        }

        Player? player = Owner.Player;
        if (player == null || participants == null || !participants.Contains(Owner))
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

            List<CardModel> hand = PileType.Hand.GetPile(player)?.Cards.ToList() ?? new List<CardModel>();
            int index = FourElementsSorrowPicking.PickIndex(hand);
            if (index < 0 || index >= hand.Count)
            {
                LocalMultiControlLogger.Info(
                    $"[四权之神] 哀：手牌为空，本次不变化: seat={player.NetId}, round={combatState.RoundNumber}");
                return;
            }

            CardModel selected = hand[index];
            CardModel sadness = combatState.CreateCard<Sadness>(player);
            await CardCmd.Transform(
                new List<CardTransformation> { new CardTransformation(selected, sadness) }, null);

            LocalMultiControlLogger.Info(
                $"[四权之神] 哀：回合末手牌变化为【悲伤】: seat={player.NetId}, round={combatState.RoundNumber}, "
                + $"原牌={selected.Id.Entry}({selected.Type}), 手牌={hand.Count}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"[四权之神] 哀：手牌变化失败（已忽略）: seat={player.NetId}, error={exception.Message}");
        }
    }
}

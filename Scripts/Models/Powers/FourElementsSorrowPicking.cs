#nullable enable

using System.Collections.Generic;
using System.Linq;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Models;

namespace LocalMultiControl.Scripts.Models.Powers;

/// <summary>
/// 【哀】的"变哪张"取数（用户 2026-12-03 拍板：**走瓦库策略**）。
///
/// 复用 -> <see cref="WakuuPriorityPicking.RankIndicesByScenario"/> 的 **Transform 档**：
/// 排序 = 打击 → 防御 → 其余（诅咒 / 状态 / 任务垫底）。
/// 对"变成【悲伤】"这种**负面**变化，最该牺牲的正是最平庸的那张（打击），所以取排序**第一位**。
///
/// ⚠ 兜底：只剩诅咒/状态（含【悲伤】自己）时排序仍会给出顺序（硬排除只是**降权**，
/// 不是剔除）⇒ 永远能选出 1 张 ⇒ 实机不会出现"没牌可选、effect 空转"。
/// </summary>
internal static class FourElementsSorrowPicking
{
    /// <summary>从手牌里挑"最该变掉"的下标（空手牌 = -1）。</summary>
    internal static int PickIndex(IReadOnlyList<CardModel> hand)
    {
        if (hand == null || hand.Count == 0)
        {
            return -1;
        }

        List<WakuuCardKind> kinds = hand
            .Select((card) => WakuuPriorityPicking.ClassifyCard(
                card.Id.Entry, (int)card.Type, card.IsSlyThisTurn, (int)card.Rarity))
            .ToList();

        return PickWorstIndex(kinds);
    }

    /// <summary>纯逻辑部分（单测入口）：按 Transform 档排序后取第一。</summary>
    internal static int PickWorstIndex(IReadOnlyList<WakuuCardKind> kinds)
    {
        if (kinds == null || kinds.Count == 0)
        {
            return -1;
        }

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Transform, kinds);
        return ranked.Count > 0 ? ranked[0] : -1;
    }
}

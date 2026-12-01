using System;
using System.Collections.Generic;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 牌组里一张牌的费用样本（纯数据，供蛇眼判据与单测）。
/// </summary>
internal readonly struct WakuuRelicCostSample
{
    public WakuuRelicCostSample(int cost, bool isXCost)
    {
        Cost = cost;
        IsXCost = isXCost;
    }

    /// <summary>印在牌面上的当前费用（含升级带来的永久减费；不可打出的牌为负数）。</summary>
    public int Cost { get; }

    /// <summary>X 费牌：混乱对它无效（随机费用被 <c>CostsX</c> 分支忽略），不参与平均。</summary>
    public bool IsXCost { get; }
}

/// <summary>牌组费用曲线的评估结果（供日志与单测断言；纯数据）。</summary>
internal readonly struct WakuuRelicCostCurve
{
    public WakuuRelicCostCurve(double average, int counted, int xCostCards, int unplayableCards)
    {
        Average = average;
        Counted = counted;
        XCostCards = xCostCards;
        UnplayableCards = unplayableCards;
    }

    /// <summary>参与平均的费用均值（没有可计费牌时为 0）。</summary>
    public double Average { get; }

    /// <summary>参与平均的张数（非 X 费、可打出的牌）。</summary>
    public int Counted { get; }

    /// <summary>被排除的 X 费张数。</summary>
    public int XCostCards { get; }

    /// <summary>被排除的不可打出张数（状态/诅咒等费用为负的牌）。</summary>
    public int UnplayableCards { get; }

    /// <summary>卡组总张数（含被排除的）。</summary>
    public int TotalCards => Counted + XCostCards + UnplayableCards;
}

/// <summary>
/// 「混乱类遗物」（异蛇之眼 / 异蛇之眼？？？）的取舍判据（用户口径 2026-12-01）。
///
/// <para><b>为什么不能只看抓率/选择率</b>：异蛇之眼每回合多抽 2 张，但每场战斗开始给【混乱】；
/// 异蛇之眼？？？则**只给混乱**。混乱（<c>ConfusedPower</c>）在抽牌时把非 X 费牌的费用
/// 随机重置为 0~3（<c>NextInt(4)</c>）。所以这两件遗物对低费卡组是纯亏，对高费卡组才划算 ——
/// 只看"别人多爱拿它"完全无法区分，必须看自家牌组的费用。</para>
///
/// <para><b>门槛由来</b>：0/1/2/3 等概率 ⇒ 混乱后每张牌的**期望费用 = 1.5**。
/// 卡组平均费用高于 1.5 才说明"随机化"整体上不吃亏，因此
/// <see cref="MinAverageEnergyCost"/> = 1.5，且要求**严格大于**（等于 1.5 是持平，不值得承担方差）。</para>
///
/// <para><b>为什么瓦库的门槛不抬更高</b>：瓦库形态本身 `ModifyMaxEnergy +1`
/// （<c>LocalWakuuFormRelic</c>），多出来的能量可以多打一张随机到低费的牌，
/// 容错比普通角色高，所以这里就按 1.5 这条"数学盈亏线"卡，不额外加严。</para>
///
/// <para><b>统计口径</b>：X 费牌（<c>CostsX</c>）随机费用被忽略 ⇒ 不参与平均；
/// 费用为负的不可打出牌（状态/诅咒）混乱也不处理 ⇒ 同样不参与平均（否则会把均值拉低，
/// 让"其实很贵"的卡组被判成便宜）。</para>
/// </summary>
internal static class WakuuConfusedRelicPolicy
{
    public const string SneckoEyeEntry = "SNECKO_EYE";

    public const string FakeSneckoEyeEntry = "FAKE_SNECKO_EYE";

    /// <summary>混乱后的期望费用（0/1/2/3 等概率平均值）。</summary>
    public const double MinAverageEnergyCost = 1.5;

    /// <summary>是否属于「给混乱」的两件遗物（按 <c>RelicModel.Id.Entry</c> 判定，大小写不敏感）。</summary>
    public static bool IsConfusingRelic(string? relicEntry)
    {
        if (string.IsNullOrWhiteSpace(relicEntry))
        {
            return false;
        }

        string entry = relicEntry.Trim();
        return string.Equals(entry, SneckoEyeEntry, StringComparison.OrdinalIgnoreCase)
               || string.Equals(entry, FakeSneckoEyeEntry, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>按卡组费用样本算费用曲线（空/null 返回全零，不抛异常）。</summary>
    public static WakuuRelicCostCurve EvaluateCostCurve(IReadOnlyList<WakuuRelicCostSample>? deck)
    {
        if (deck == null || deck.Count == 0)
        {
            return new WakuuRelicCostCurve(0.0, 0, 0, 0);
        }

        long sum = 0;
        int counted = 0;
        int xCost = 0;
        int unplayable = 0;
        for (int i = 0; i < deck.Count; i++)
        {
            WakuuRelicCostSample card = deck[i];
            if (card.IsXCost)
            {
                xCost++;
                continue;
            }

            if (card.Cost < 0)
            {
                unplayable++;
                continue;
            }

            sum += card.Cost;
            counted++;
        }

        double average = counted > 0 ? (double)sum / counted : 0.0;
        return new WakuuRelicCostCurve(average, counted, xCost, unplayable);
    }

    /// <summary>
    /// 这件遗物要不要进入候选：非混乱类遗物一律放行；混乱类要求卡组平均费用 &gt; 1.5。
    /// 没有任何可计费牌（空卡组 / 全是 X 费与不可打牌）视为"太便宜"，不拿。
    /// </summary>
    public static bool ShouldConsider(string? relicEntry, WakuuRelicCostCurve curve)
    {
        if (!IsConfusingRelic(relicEntry))
        {
            return true;
        }

        return curve.Counted > 0 && curve.Average > MinAverageEnergyCost;
    }
}

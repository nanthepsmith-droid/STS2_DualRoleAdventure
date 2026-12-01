using System.Collections.Generic;
using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 蛇眼判据（2026-12-01 用户口径）：
/// 混乱类遗物（异蛇之眼 / 异蛇之眼？？？）不能只看抓率，要看瓦库卡组平均费用
/// （混乱把非 X 费随机成 0~3，期望 1.5 ⇒ 均值必须严格高于 1.5）。
/// </summary>
[TestFixture]
public class WakuuConfusedRelicPolicyTests
{
    private static List<WakuuRelicCostSample> Deck(params int[] costs)
    {
        List<WakuuRelicCostSample> deck = new();
        foreach (int cost in costs)
        {
            deck.Add(new WakuuRelicCostSample(cost, isXCost: false));
        }

        return deck;
    }

    [Test]
    public void 两件蛇眼都识别为混乱类遗物()
    {
        Assert.That(WakuuConfusedRelicPolicy.IsConfusingRelic("SNECKO_EYE"), Is.True);
        Assert.That(WakuuConfusedRelicPolicy.IsConfusingRelic("FAKE_SNECKO_EYE"), Is.True);
        // 大小写不敏感（不同版本/第三方 id 大小写习惯不一）
        Assert.That(WakuuConfusedRelicPolicy.IsConfusingRelic("snecko_eye"), Is.True);
        Assert.That(WakuuConfusedRelicPolicy.IsConfusingRelic("Fake_Snecko_Eye"), Is.True);
    }

    [Test]
    public void 其他遗物一律放行()
    {
        Assert.That(WakuuConfusedRelicPolicy.IsConfusingRelic("STRIKE_DUMMY"), Is.False);
        Assert.That(WakuuConfusedRelicPolicy.IsConfusingRelic(null), Is.False);
        Assert.That(WakuuConfusedRelicPolicy.IsConfusingRelic("  "), Is.False);
        // 空卡组也不该影响非蛇眼遗物
        Assert.That(
            WakuuConfusedRelicPolicy.ShouldConsider("STRIKE_DUMMY", WakuuConfusedRelicPolicy.EvaluateCostCurve(null)),
            Is.True);
    }

    [Test]
    public void 平均费用严格高于阈值才拿()
    {
        WakuuRelicCostCurve rich = WakuuConfusedRelicPolicy.EvaluateCostCurve(Deck(2, 2, 3));
        WakuuRelicCostCurve exact = WakuuConfusedRelicPolicy.EvaluateCostCurve(Deck(0, 1, 2, 3));
        WakuuRelicCostCurve cheap = WakuuConfusedRelicPolicy.EvaluateCostCurve(Deck(0, 0, 1));

        Assert.That(rich.Average, Is.EqualTo(7.0 / 3.0).Within(1e-9));
        Assert.That(WakuuConfusedRelicPolicy.ShouldConsider("SNECKO_EYE", rich), Is.True);

        // 0/1/2/3 正好 1.5 = 持平，不值得承担方差
        Assert.That(exact.Average, Is.EqualTo(1.5).Within(1e-9));
        Assert.That(WakuuConfusedRelicPolicy.ShouldConsider("SNECKO_EYE", exact), Is.False);

        Assert.That(WakuuConfusedRelicPolicy.ShouldConsider("FAKE_SNECKO_EYE", cheap), Is.False);
    }

    [Test]
    public void X费与不可打牌不参与平均()
    {
        // [X费, 不可打(-1), 3, 3] ⇒ 只算两张 3 费，均值 3
        List<WakuuRelicCostSample> deck = new()
        {
            new WakuuRelicCostSample(0, isXCost: true),
            new WakuuRelicCostSample(-1, isXCost: false),
            new WakuuRelicCostSample(3, isXCost: false),
            new WakuuRelicCostSample(3, isXCost: false),
        };

        WakuuRelicCostCurve curve = WakuuConfusedRelicPolicy.EvaluateCostCurve(deck);
        Assert.That(curve.Counted, Is.EqualTo(2));
        Assert.That(curve.XCostCards, Is.EqualTo(1));
        Assert.That(curve.UnplayableCards, Is.EqualTo(1));
        Assert.That(curve.TotalCards, Is.EqualTo(4));
        Assert.That(curve.Average, Is.EqualTo(3.0).Within(1e-9));
        Assert.That(WakuuConfusedRelicPolicy.ShouldConsider("SNECKO_EYE", curve), Is.True);
    }

    [Test]
    public void 全是X费或空卡组时不拿蛇眼()
    {
        List<WakuuRelicCostSample> allX = new()
        {
            new WakuuRelicCostSample(0, isXCost: true),
            new WakuuRelicCostSample(0, isXCost: true),
        };

        WakuuRelicCostCurve xCurve = WakuuConfusedRelicPolicy.EvaluateCostCurve(allX);
        Assert.That(xCurve.Counted, Is.EqualTo(0));
        Assert.That(xCurve.Average, Is.EqualTo(0.0));
        Assert.That(WakuuConfusedRelicPolicy.ShouldConsider("SNECKO_EYE", xCurve), Is.False);

        WakuuRelicCostCurve empty = WakuuConfusedRelicPolicy.EvaluateCostCurve(new List<WakuuRelicCostSample>());
        Assert.That(empty.Counted, Is.EqualTo(0));
        Assert.That(WakuuConfusedRelicPolicy.ShouldConsider("FAKE_SNECKO_EYE", empty), Is.False);
    }
}

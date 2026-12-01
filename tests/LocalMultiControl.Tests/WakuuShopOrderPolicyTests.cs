using System.Collections.Generic;
using System.Linq;
using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 商店采购顺序纯逻辑（2026-11-10 用户口径）：
/// ① 有诅咒且删牌买得起 ⇒ 先删诅咒；
/// ② 卡组 ≥ 40 且店里没有"很好的牌" ⇒ 先遗物、再删牌；
/// ③ 其余保持「卡 → 遗物 → 药水 → 删牌」。
/// </summary>
[TestFixture]
public class WakuuShopOrderPolicyTests
{
    [Test]
    public void 常态_卡先遗物再药水最后删牌()
    {
        IReadOnlyList<WakuuShopStep> order = WakuuShopOrderPolicy.Decide(
            deckSize: 20, curseCount: 0, hasGoodCard: false, removalAffordable: true);

        Assert.That(order, Is.EqualTo(new[]
        {
            WakuuShopStep.Cards, WakuuShopStep.Relics, WakuuShopStep.Potions, WakuuShopStep.Removal,
        }));
    }

    [Test]
    public void 有诅咒_先删诅咒再买东西()
    {
        IReadOnlyList<WakuuShopStep> order = WakuuShopOrderPolicy.Decide(
            deckSize: 20, curseCount: 2, hasGoodCard: true, removalAffordable: true);

        Assert.That(order.First(), Is.EqualTo(WakuuShopStep.Removal), "有诅咒时删牌必须先做");
        Assert.That(order.Count, Is.EqualTo(4));
        Assert.That(order, Is.EqualTo(new[]
        {
            WakuuShopStep.Removal, WakuuShopStep.Cards, WakuuShopStep.Relics, WakuuShopStep.Potions,
        }));
    }

    [Test]
    public void 有诅咒但删不起_回退常态顺序()
    {
        IReadOnlyList<WakuuShopStep> order = WakuuShopOrderPolicy.Decide(
            deckSize: 20, curseCount: 3, hasGoodCard: false, removalAffordable: false);

        Assert.That(order.First(), Is.EqualTo(WakuuShopStep.Cards));
        Assert.That(order.Last(), Is.EqualTo(WakuuShopStep.Removal));
    }

    [Test]
    public void 大卡组且没好牌_先遗物再删牌()
    {
        IReadOnlyList<WakuuShopStep> order = WakuuShopOrderPolicy.Decide(
            deckSize: WakuuShopOrderPolicy.BigDeckThreshold, curseCount: 0, hasGoodCard: false,
            removalAffordable: true);

        Assert.That(order, Is.EqualTo(new[]
        {
            WakuuShopStep.Relics, WakuuShopStep.Removal, WakuuShopStep.Cards, WakuuShopStep.Potions,
        }));
    }

    [Test]
    public void 大卡组但店里有好牌_恢复常态顺序()
    {
        IReadOnlyList<WakuuShopStep> order = WakuuShopOrderPolicy.Decide(
            deckSize: 45, curseCount: 0, hasGoodCard: true, removalAffordable: true);

        Assert.That(order, Is.EqualTo(new[]
        {
            WakuuShopStep.Cards, WakuuShopStep.Relics, WakuuShopStep.Potions, WakuuShopStep.Removal,
        }));
    }

    [Test]
    public void 卡组刚好不到阈值_不触发大卡组规则()
    {
        IReadOnlyList<WakuuShopStep> order = WakuuShopOrderPolicy.Decide(
            deckSize: WakuuShopOrderPolicy.BigDeckThreshold - 1, curseCount: 0, hasGoodCard: false,
            removalAffordable: true);

        Assert.That(order.First(), Is.EqualTo(WakuuShopStep.Cards));
    }

    [Test]
    public void 有诅咒且大卡组_诅咒优先于大卡组规则()
    {
        IReadOnlyList<WakuuShopStep> order = WakuuShopOrderPolicy.Decide(
            deckSize: 50, curseCount: 1, hasGoodCard: false, removalAffordable: true);

        Assert.That(order.First(), Is.EqualTo(WakuuShopStep.Removal));
    }

    [Test]
    public void 假商人只有遗物_只保留遗物这一步()
    {
        IReadOnlyList<WakuuShopStep> order = WakuuShopOrderPolicy.Decide(
            deckSize: 20, curseCount: 0, hasGoodCard: false, removalAffordable: false);

        IReadOnlyList<WakuuShopStep> filtered = WakuuShopOrderPolicy.FilterByStock(
            order, hasCards: false, hasRelics: true, hasPotions: false, hasRemoval: false);

        Assert.That(filtered, Is.EqualTo(new[] { WakuuShopStep.Relics }));
    }

    [Test]
    public void 裁剪只去空品类_不改相对顺序()
    {
        // 有诅咒 ⇒ 顺序是 Removal, Cards, Relics, Potions；店里没有卡/药水/删牌 ⇒ 只剩 Relics
        IReadOnlyList<WakuuShopStep> order = WakuuShopOrderPolicy.Decide(
            deckSize: 20, curseCount: 2, hasGoodCard: true, removalAffordable: true);

        IReadOnlyList<WakuuShopStep> filtered = WakuuShopOrderPolicy.FilterByStock(
            order, hasCards: false, hasRelics: true, hasPotions: false, hasRemoval: false);
        Assert.That(filtered, Is.EqualTo(new[] { WakuuShopStep.Relics }));

        // 都有 ⇒ 原样返回
        IReadOnlyList<WakuuShopStep> all = WakuuShopOrderPolicy.FilterByStock(
            order, hasCards: true, hasRelics: true, hasPotions: true, hasRemoval: true);
        Assert.That(all, Is.EqualTo(order));

        // 全无 ⇒ 空
        Assert.That(
            WakuuShopOrderPolicy.FilterByStock(
                order, hasCards: false, hasRelics: false, hasPotions: false, hasRemoval: false),
            Is.Empty);
        // null 也不抛
        Assert.That(
            WakuuShopOrderPolicy.FilterByStock(null, true, true, true, true),
            Is.Empty);
    }
}

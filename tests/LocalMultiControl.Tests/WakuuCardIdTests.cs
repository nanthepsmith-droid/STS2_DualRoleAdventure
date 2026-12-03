using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 基础打击/防御卡 id 判定纯函数测试（火堆休息自动选择用）。
/// </summary>
[TestFixture]
public class WakuuCardIdTests
{
    [TestCase("STRIKE_RED", true)]
    [TestCase("STRIKE_GREEN", true)]
    [TestCase("STRIKE_BLUE", true)]
    [TestCase("STRIKE_PURPLE", true)]
    [TestCase("DEFEND_RED", true)]
    [TestCase("DEFEND_GREEN", true)]
    [TestCase("DEFEND_BLUE", true)]
    [TestCase("DEFEND_PURPLE", true)]
    [TestCase("STRIKE", true)]
    [TestCase("DEFEND", true)]
    [TestCase("PERFECTED_STRIKE", true)] // 打击类变体
    [TestCase("SELF_DEFEND", true)]      // 防御类变体
    [TestCase("HEAVY_BLADE", false)]
    [TestCase("FLAME_BARRIER", false)]
    [TestCase("CARBON_FIBER", false)]
    [TestCase("", false)]
    public void IsBasicStrikeOrDefendId_大小写无关命中与未命中(string id, bool expected)
    {
        Assert.That(WakuuCardId.IsBasicStrikeOrDefendId(id), Is.EqualTo(expected));
    }

    [Test]
    public void IsBasicStrikeOrDefendId_小写id也命中()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WakuuCardId.IsBasicStrikeOrDefendId("strike_red"), Is.True);
            Assert.That(WakuuCardId.IsBasicStrikeOrDefendId("defend_red"), Is.True);
            Assert.That(WakuuCardId.IsBasicStrikeOrDefendId("heavy_blade"), Is.False);
        });
    }

    [Test]
    public void IsBasicStrikeOrDefendId_混合大小写命中()
    {
        Assert.That(WakuuCardId.IsBasicStrikeOrDefendId("StRiKe_ReD"), Is.True);
    }

    [Test]
    public void IsBasicStrikeOrDefendId_null抛异常()
    {
        Assert.That(() => WakuuCardId.IsBasicStrikeOrDefendId(null!), Throws.TypeOf<ArgumentNullException>());
    }

    // ------------------------------------------------------------------
    // 2026-12-03：**带稀有度**的重载 = 判"基础卡"的正确入口。
    // 原版 `ULTIMATE_DEFEND`(Uncommon) / `POMMEL_STRIKE`(Common) 名字里带 DEFEND/STRIKE，
    // 但都不是基础卡 —— 只按 id 子串会把它们当垃圾（赌徒特酿换掉 / 附魔垫底 / 锻造跳过）。
    // ------------------------------------------------------------------

    [Test]
    public void 带稀有度_基础打击防御才命中()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WakuuCardId.IsBasicStrikeOrDefendId("STRIKE_IRONCLAD", WakuuCardId.RarityBasic), Is.True);
            Assert.That(WakuuCardId.IsBasicStrikeOrDefendId("DEFEND_IRONCLAD", WakuuCardId.RarityBasic), Is.True);
            // Uncommon(4) / Common(2) 都不是基础卡
            Assert.That(WakuuCardId.IsBasicStrikeOrDefendId("ULTIMATE_DEFEND", 4), Is.False);
            Assert.That(WakuuCardId.IsBasicStrikeOrDefendId("POMMEL_STRIKE", 2), Is.False);
            // 基础卡即使稀有度写 None(0) 也不算（与 ClassifyCard 口径一致）
            Assert.That(WakuuCardId.IsBasicStrikeOrDefendId("DEFEND_IRONCLAD", 0), Is.False);
        });
    }

    [Test]
    public void 带稀有度_打击与防御分开判()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WakuuCardId.IsBasicStrikeId("POMMEL_STRIKE", 2), Is.False);
            Assert.That(WakuuCardId.IsBasicStrikeId("STRIKE_SILENT", WakuuCardId.RarityBasic), Is.True);
            Assert.That(WakuuCardId.IsBasicDefendId("ULTIMATE_DEFEND", 4), Is.False);
            Assert.That(WakuuCardId.IsBasicDefendId("DEFEND_SILENT", WakuuCardId.RarityBasic), Is.True);
            // 交叉：打击判定不能命中防御卡
            Assert.That(WakuuCardId.IsBasicStrikeId("DEFEND_SILENT", WakuuCardId.RarityBasic), Is.False);
            Assert.That(WakuuCardId.IsBasicDefendId("STRIKE_SILENT", WakuuCardId.RarityBasic), Is.False);
        });
    }
}

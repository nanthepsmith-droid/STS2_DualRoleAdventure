using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 角色头顶号位标签的门禁与文本（2026-12-07）。纯逻辑：只钉「这一席挂不挂」与「写什么字」，
/// 颜色/摆位在节点侧（<c>LocalCombatVisualCompanionNode</c>）。
/// </summary>
[TestFixture]
public class SeatIndexLabelPolicyTests
{
    [Test]
    public void 门禁_开关_本地多控_本地席位_非临时席位_存活同时成立()
    {
        Assert.That(SeatIndexLabelPolicy.ShouldShow(true, true, true, false, true), Is.True);
        Assert.That(SeatIndexLabelPolicy.ShouldShow(false, true, true, false, true), Is.False, "开关关");
        Assert.That(SeatIndexLabelPolicy.ShouldShow(true, false, true, false, true), Is.False, "非本地多控");
        Assert.That(SeatIndexLabelPolicy.ShouldShow(true, true, false, false, true), Is.False, "不是本机会话席位");
        Assert.That(SeatIndexLabelPolicy.ShouldShow(true, true, true, true, true), Is.False, "临时席位（战神/分身）不挂");
        Assert.That(SeatIndexLabelPolicy.ShouldShow(true, true, true, false, false), Is.False, "已死亡/离场");
    }

    [Test]
    public void 文本_真人P_瓦库B_席位号从1起()
    {
        Assert.That(SeatIndexLabelPolicy.ResolveText(0, wakuuDriven: false), Is.EqualTo("P1"));
        Assert.That(SeatIndexLabelPolicy.ResolveText(2, wakuuDriven: false), Is.EqualTo("P3"));
        Assert.That(SeatIndexLabelPolicy.ResolveText(0, wakuuDriven: true), Is.EqualTo("B1"));
        Assert.That(SeatIndexLabelPolicy.ResolveText(11, wakuuDriven: true), Is.EqualTo("B12"));
    }

    [Test]
    public void 文本_无效下标返回空串()
    {
        Assert.That(SeatIndexLabelPolicy.ResolveText(-1, wakuuDriven: false), Is.Empty);
        Assert.That(SeatIndexLabelPolicy.ResolveText(-7, wakuuDriven: true), Is.Empty);
    }

    [Test]
    public void 文本_B前缀可被节点侧用于配色()
    {
        // 节点侧用 text.StartsWith('B') 判瓦库席位 ⇒ 两种前缀必须互不包含。
        Assert.That(SeatIndexLabelPolicy.ResolveText(0, wakuuDriven: true).StartsWith('B'), Is.True);
        Assert.That(SeatIndexLabelPolicy.ResolveText(0, wakuuDriven: false).StartsWith('B'), Is.False);
    }
}

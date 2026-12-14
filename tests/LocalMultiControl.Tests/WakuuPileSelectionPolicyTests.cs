using LocalMultiControl.Scripts.Runtime;

using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 2026-12-13 r471 局登记（TODO §P2「托管少打"选空堆"的牌」）：从指定牌堆选牌、而该堆为空时，
/// 打出去只花费用与这张牌 —— 托管应当跳过。
///
/// 卡表是**逐张核对 0.115 反编译源码**列出来的（`Core/Models/Cards/*.cs` 里 `FromCombatPile`
/// 且除此之外没有任何结算的那批）。带伤害 / 格挡 / 洗牌兜底的牌一律不进来（牌堆空时它们照样有结算）。
/// </summary>
[TestFixture]
public class WakuuPileSelectionPolicyTests
{
    [Test]
    public void 降灵从抽牌堆选牌()
    {
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("SEANCE", out WakuuPileSelectionSpec spec), Is.True);
        Assert.That(spec.Pile, Is.EqualTo(WakuuPileSelectionPile.Draw));
        Assert.That(spec.Filter, Is.EqualTo(WakuuPileSelectionFilter.Any));
        Assert.That(spec.TargetsAllyPile, Is.False);
    }

    [Test]
    public void 秘密技法只认技能牌_秘密武器只认攻击牌()
    {
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("SECRET_TECHNIQUE", out WakuuPileSelectionSpec technique), Is.True);
        Assert.That(technique.Filter, Is.EqualTo(WakuuPileSelectionFilter.Skill));

        Assert.That(WakuuPileSelectionPolicy.TryDescribe("SECRET_WEAPON", out WakuuPileSelectionSpec weapon), Is.True);
        Assert.That(weapon.Filter, Is.EqualTo(WakuuPileSelectionFilter.Attack));
    }

    [Test]
    public void 锁定只认射击牌()
    {
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("LOCKED_IN", out WakuuPileSelectionSpec spec), Is.True);
        Assert.That(spec.Pile, Is.EqualTo(WakuuPileSelectionPile.Draw));
        Assert.That(spec.Filter, Is.EqualTo(WakuuPileSelectionFilter.ShootTag));
    }

    [Test]
    public void 指导选的是队友抽牌堆()
    {
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("TUTOR", out WakuuPileSelectionSpec spec), Is.True);
        Assert.That(spec.Pile, Is.EqualTo(WakuuPileSelectionPile.Draw));
        Assert.That(spec.TargetsAllyPile, Is.True);
    }

    [Test]
    public void 清淤从弃牌堆选牌()
    {
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("DREDGE", out WakuuPileSelectionSpec spec), Is.True);
        Assert.That(spec.Pile, Is.EqualTo(WakuuPileSelectionPile.Discard));
        Assert.That(spec.TargetsAllyPile, Is.False);
    }

    [Test]
    public void 冲锋与许愿在表里()
    {
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("CHARGE", out _), Is.True);
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("WISH", out _), Is.True);
    }

    [Test]
    public void 带伤害或格挡或洗牌兜底的牌不进表()
    {
        // 探寻打击：先造成伤害，再从抽牌堆随机几张里选一张 ⇒ 牌堆空也照样有伤害。
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("SEEKER_STRIKE", out _), Is.False);
        // 头槌 / 全息影像 / 宇宙冷漠：先生成伤害或格挡。
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("HEADBUTT", out _), Is.False);
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("HOLOGRAM", out _), Is.False);
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("COSMIC_INDIFFERENCE", out _), Is.False);
        // KI_CHANT：抽牌堆空会先把弃牌堆洗回来。
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("KI_CHANT", out _), Is.False);
        // 洁净：先召唤 3。
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("CLEANSE", out _), Is.False);
    }

    [Test]
    public void 未知卡与空id都不认()
    {
        Assert.That(WakuuPileSelectionPolicy.TryDescribe(null, out _), Is.False);
        Assert.That(WakuuPileSelectionPolicy.TryDescribe(string.Empty, out _), Is.False);

        // 第三方同机制卡在认出机制前不加进来（宁可白打一张，也不要把有用的牌扣死）。
        Assert.That(WakuuPileSelectionPolicy.TryDescribe("SOME_THIRDPARTY_PULL", out _), Is.False);
    }

    [Test]
    public void 牌堆空才跳过()
    {
        Assert.That(
            WakuuPileSelectionPolicy.TryDescribe("SEANCE", out WakuuPileSelectionSpec spec),
            Is.True);

        Assert.That(WakuuPileSelectionPolicy.ShouldSkip(in spec, selectableCount: 0), Is.True);
        Assert.That(WakuuPileSelectionPolicy.ShouldSkip(in spec, selectableCount: 1), Is.False);
    }

    [Test]
    public void 空堆原因写清楚是哪个牌堆()
    {
        Assert.That(
            WakuuPileSelectionPolicy.TryDescribe("SEANCE", out WakuuPileSelectionSpec seance),
            Is.True);
        Assert.That(WakuuPileSelectionPolicy.DescribeEmptyReason(in seance), Is.EqualTo("抽牌堆=0"));

        Assert.That(
            WakuuPileSelectionPolicy.TryDescribe("SECRET_WEAPON", out WakuuPileSelectionSpec weapon),
            Is.True);
        Assert.That(WakuuPileSelectionPolicy.DescribeEmptyReason(in weapon), Is.EqualTo("抽牌堆无攻击牌"));

        Assert.That(
            WakuuPileSelectionPolicy.TryDescribe("LOCKED_IN", out WakuuPileSelectionSpec lockedIn),
            Is.True);
        Assert.That(WakuuPileSelectionPolicy.DescribeEmptyReason(in lockedIn), Is.EqualTo("抽牌堆无射击牌"));

        Assert.That(
            WakuuPileSelectionPolicy.TryDescribe("TUTOR", out WakuuPileSelectionSpec tutor),
            Is.True);
        Assert.That(WakuuPileSelectionPolicy.DescribeEmptyReason(in tutor), Is.EqualTo("队友抽牌堆=0"));

        Assert.That(
            WakuuPileSelectionPolicy.TryDescribe("DREDGE", out WakuuPileSelectionSpec dredge),
            Is.True);
        Assert.That(WakuuPileSelectionPolicy.DescribeEmptyReason(in dredge), Is.EqualTo("弃牌堆=0"));
    }
}

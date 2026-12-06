using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 瓦库火堆优先级判定表（2026-12-05 拍板）：生存闸门、一次性质变、永久成长、牌组经营、
/// 克隆按张数降档、宠物复活不再设硬闸门、第三方只做兜底。
/// </summary>
[TestFixture]
public class WakuuRestPriorityPolicyTests
{
    private static WakuuRestSnapshot Make(
        bool heal = false,
        bool smith = false,
        bool mend = false,
        bool clone = false,
        bool cook = false,
        bool dig = false,
        bool evolve = false,
        bool hatch = false,
        bool kindle = false,
        bool lift = false,
        bool restore = false,
        bool other = false,
        bool third = false,
        decimal self = 1m,
        decimal ally = 1m,
        bool hasAlly = false,
        bool full = true,
        bool preferred = false,
        bool any = false,
        int junk = 0,
        int cloneCount = 0,
        bool cloneBasic = false,
        decimal wuppy = 1m)
    {
        return new WakuuRestSnapshot(
            heal, smith, mend, clone, cook, dig, evolve, hatch, kindle, lift, restore, other, third,
            self, ally, hasAlly, full, preferred, any, junk, cloneCount, cloneBasic, wuppy);
    }

    private static WakuuRestPick Pick(WakuuRestSnapshot snapshot)
    {
        return WakuuRestPriorityPolicy.Decide(snapshot).Pick;
    }

    [Test]
    public void 没有任何可用选项时返回None()
    {
        WakuuRestDecision decision = WakuuRestPriorityPolicy.Decide(Make());
        Assert.Multiple(() =>
        {
            Assert.That(decision.Pick, Is.EqualTo(WakuuRestPick.None));
            Assert.That(decision.Reason, Does.Contain("无可用选项"));
        });
    }

    [Test]
    public void 自己低血优先睡觉()
    {
        Assert.That(Pick(Make(heal: true, smith: true, self: 0.4m)), Is.EqualTo(WakuuRestPick.Heal));
    }

    [Test]
    public void 自己低血时生存优先于进化()
    {
        Assert.That(
            Pick(Make(heal: true, evolve: true, self: 0.4m)),
            Is.EqualTo(WakuuRestPick.Heal),
            "任务链质变也不能压过生存闸门");
    }

    [Test]
    public void 队友低血自己健康时愈合队友()
    {
        Assert.That(
            Pick(Make(heal: true, mend: true, ally: 0.4m, hasAlly: true)),
            Is.EqualTo(WakuuRestPick.Mend));
    }

    [Test]
    public void 自己低但队友更低时救队友()
    {
        Assert.That(
            Pick(Make(heal: true, mend: true, self: 0.3m, ally: 0.2m, hasAlly: true)),
            Is.EqualTo(WakuuRestPick.Mend),
            "救比例最低者");
    }

    [Test]
    public void 队友低但自己更低时救自己()
    {
        Assert.That(
            Pick(Make(heal: true, mend: true, self: 0.2m, ally: 0.3m, hasAlly: true)),
            Is.EqualTo(WakuuRestPick.Heal));
    }

    [Test]
    public void 双方比例相等时平手救自己()
    {
        Assert.That(
            Pick(Make(heal: true, mend: true, self: 0.3m, ally: 0.3m, hasAlly: true)),
            Is.EqualTo(WakuuRestPick.Heal));
    }

    [Test]
    public void 血量正好50不算低血()
    {
        Assert.That(
            Pick(Make(heal: true, kindle: true, self: 0.5m)),
            Is.EqualTo(WakuuRestPick.Kindle),
            "闸门是严格小于 50%");
    }

    [Test]
    public void 没有存活队友时永不选Mend()
    {
        WakuuRestSnapshot snapshot = Make(heal: true, mend: true, ally: 0.2m, hasAlly: false);
        Assert.That(Pick(snapshot), Is.Not.EqualTo(WakuuRestPick.Mend));
    }

    [Test]
    public void 全员健康时愈合排在成长之后()
    {
        Assert.That(
            Pick(Make(kindle: true, mend: true, ally: 0.6m, hasAlly: true)),
            Is.EqualTo(WakuuRestPick.Kindle),
            "全员 ≥50% 时 MEND 垫底");
    }

    [Test]
    public void 满血时点燃优先于举重()
    {
        Assert.That(Pick(Make(kindle: true, lift: true)), Is.EqualTo(WakuuRestPick.Kindle));
    }

    [Test]
    public void 满血时孵化优先于挖矿和锻造()
    {
        Assert.That(
            Pick(Make(hatch: true, dig: true, smith: true, any: true)),
            Is.EqualTo(WakuuRestPick.Hatch));
    }

    [Test]
    public void 垃圾牌不足两张时不选烹饪()
    {
        Assert.That(
            Pick(Make(cook: true, dig: true, junk: 1)),
            Is.EqualTo(WakuuRestPick.Dig),
            "只有 1 张垃圾可删时烹饪不划算");
    }

    [Test]
    public void 垃圾牌够两张时选烹饪()
    {
        Assert.That(Pick(Make(cook: true, dig: true, junk: 2)), Is.EqualTo(WakuuRestPick.Cook));
    }

    [Test]
    public void 非满血只有基础牌可升时锻造不提前()
    {
        WakuuRestSnapshot snapshot = Make(smith: true, dig: true, preferred: false, any: true, full: false);
        Assert.That(Pick(snapshot), Is.EqualTo(WakuuRestPick.Dig));
    }

    [Test]
    public void 满血时基础牌也锻造()
    {
        Assert.That(
            Pick(Make(smith: true, preferred: false, any: true, full: true)),
            Is.EqualTo(WakuuRestPick.Smith));
    }

    [Test]
    public void 宠物0血也能被恢复复活()
    {
        Assert.That(
            Pick(Make(restore: true, wuppy: 0m)),
            Is.EqualTo(WakuuRestPick.Restore),
            "0 血不是永久损失，RESTORE 仍可选");
    }

    [Test]
    public void 宠物低血不会压过点燃或举重()
    {
        Assert.That(
            Pick(Make(restore: true, kindle: true, wuppy: 0m)),
            Is.EqualTo(WakuuRestPick.Kindle),
            "取消原 T1 宠物保命硬闸门");
    }

    [Test]
    public void 克隆一张时保持质变档()
    {
        Assert.That(
            Pick(Make(clone: true, hatch: true, cloneCount: 1)),
            Is.EqualTo(WakuuRestPick.Clone));
    }

    [Test]
    public void 克隆两张时降到举重之后()
    {
        Assert.That(
            Pick(Make(clone: true, lift: true, cook: true, junk: 2, cloneCount: 2)),
            Is.EqualTo(WakuuRestPick.Lift));
    }

    [Test]
    public void 克隆两张时仍优先于烹饪()
    {
        Assert.That(
            Pick(Make(clone: true, cook: true, dig: true, junk: 2, cloneCount: 2)),
            Is.EqualTo(WakuuRestPick.Clone));
    }

    [Test]
    public void 克隆三张时降到锻造之后()
    {
        Assert.That(
            Pick(Make(clone: true, smith: true, any: true, preferred: true, cloneCount: 3)),
            Is.EqualTo(WakuuRestPick.Smith));
    }

    [Test]
    public void 克隆三张时先处理治疗缺口()
    {
        Assert.That(
            Pick(Make(clone: true, heal: true, self: 0.8m, cloneCount: 3)),
            Is.EqualTo(WakuuRestPick.Heal));
    }

    [Test]
    public void 克隆五张时只做绝对兜底()
    {
        Assert.That(Pick(Make(clone: true, cloneCount: 5)), Is.EqualTo(WakuuRestPick.Clone));
        Assert.That(
            Pick(Make(clone: true, heal: true, self: 0.8m, cloneCount: 5)),
            Is.EqualTo(WakuuRestPick.Heal));
    }

    [Test]
    public void 附魔在打击防御上时克隆降到治疗之后()
    {
        Assert.That(
            Pick(Make(clone: true, hatch: true, cloneCount: 1, cloneBasic: true)),
            Is.EqualTo(WakuuRestPick.Hatch),
            "基础牌克隆不占质变档");
        Assert.That(
            Pick(Make(clone: true, smith: true, any: true, cloneCount: 1, cloneBasic: true)),
            Is.EqualTo(WakuuRestPick.Smith));
    }

    [Test]
    public void 只剩第三方选项时兜底选中()
    {
        WakuuRestDecision decision = WakuuRestPriorityPolicy.Decide(Make(third: true));
        Assert.Multiple(() =>
        {
            Assert.That(decision.Pick, Is.EqualTo(WakuuRestPick.ThirdParty));
            Assert.That(decision.Reason, Does.Contain("第三方"));
        });
    }

    [Test]
    public void 有可用项但全被条件挡住时仍会兜底点一个()
    {
        WakuuRestDecision decision = WakuuRestPriorityPolicy.Decide(Make(cook: true, junk: 0));
        Assert.Multiple(() =>
        {
            Assert.That(decision.Pick, Is.EqualTo(WakuuRestPick.AnyEnabled));
            Assert.That(decision.Reason, Does.Contain("保证火堆完成"));
        });
    }

    [Test]
    public void 克隆档位速查符合拍板阈值()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WakuuRestPriorityPolicy.CloneTierFor(1, false), Is.EqualTo(1));
            Assert.That(WakuuRestPriorityPolicy.CloneTierFor(2, false), Is.EqualTo(2));
            Assert.That(WakuuRestPriorityPolicy.CloneTierFor(3, false), Is.EqualTo(3));
            Assert.That(WakuuRestPriorityPolicy.CloneTierFor(5, false), Is.EqualTo(4));
            Assert.That(WakuuRestPriorityPolicy.CloneTierFor(1, true), Is.EqualTo(3), "基础牌克隆降档");
            Assert.That(WakuuRestPriorityPolicy.CloneTierFor(5, true), Is.EqualTo(4));
        });
    }
}

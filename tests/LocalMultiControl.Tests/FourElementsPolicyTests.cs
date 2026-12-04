using LocalMultiControl.Scripts.Models.Powers;
using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 「四权之神」（2026-12-04 用户拍板：只实装"死亡爆 4 个分身"）纯逻辑用例：
/// 1/4 血 / 保命回血 / 计数上限 / 死亡拦截判据 / 【喜】手牌上限 / 【哀】选牌（Transform 档取最平庸的一张）。
/// </summary>
[TestFixture]
public class FourElementsPolicyTests
{
    [Test]
    public void 分身血量是本体四分之一且最少一点()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.ResolveQuarterHp(80), Is.EqualTo(20));
            Assert.That(FourElementsPolicy.ResolveQuarterHp(81), Is.EqualTo(20), "向下取整");
            Assert.That(FourElementsPolicy.ResolveQuarterHp(3), Is.EqualTo(1), "最少 1 点（3/4=0）");
            Assert.That(FourElementsPolicy.ResolveQuarterHp(1), Is.EqualTo(1), "最少 1 点");
            Assert.That(FourElementsPolicy.ResolveQuarterHp(0), Is.EqualTo(1), "异常输入也收在 1");
        });
    }

    [Test]
    public void 保命回血是半血且最少一点()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.ResolveRescueHeal(80), Is.EqualTo(40));
            Assert.That(FourElementsPolicy.ResolveRescueHeal(1), Is.EqualTo(1));
            Assert.That(FourElementsPolicy.ResolveRescueHeal(0), Is.EqualTo(1));
        });
    }

    [Test]
    public void 死亡触发判据四条同时满足()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.CanPreventDeath(true, true, true, 1), Is.True);
            Assert.That(FourElementsPolicy.CanPreventDeath(false, true, true, 1), Is.False, "开关关着不拦");
            Assert.That(FourElementsPolicy.CanPreventDeath(true, false, true, 1), Is.False, "非战斗不拦");
            Assert.That(FourElementsPolicy.CanPreventDeath(true, true, false, 1), Is.False, "不是自己主人不拦");
            Assert.That(FourElementsPolicy.CanPreventDeath(true, true, true, 0), Is.False, "没计数不拦");
        });
    }

    [Test]
    public void 休息处加次数按上限三收住()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.ResolveChargeAfterRest(1), Is.EqualTo(2));
            Assert.That(FourElementsPolicy.ResolveChargeAfterRest(2), Is.EqualTo(3));
            Assert.That(FourElementsPolicy.ResolveChargeAfterRest(3), Is.EqualTo(3), "上限 3");
            Assert.That(FourElementsPolicy.CanGainRestCharge(true, 3), Is.False);
            Assert.That(FourElementsPolicy.CanGainRestCharge(false, 0), Is.False, "开关关着不注入");
            Assert.That(FourElementsPolicy.CanGainRestCharge(true, 2), Is.True);
        });
    }

    [Test]
    public void 喜悦只在手牌有空位时塞()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.HandLimit, Is.EqualTo(10), "原版手牌上限 = 10");
            Assert.That(FourElementsPolicy.ShouldAddJoy(0), Is.True);
            Assert.That(FourElementsPolicy.ShouldAddJoy(9), Is.True, "9 张塞 1 张正好 10");
            Assert.That(FourElementsPolicy.ShouldAddJoy(10), Is.False, "满手不塞");
        });
    }

    [Test]
    public void 怒返回倍率而不是伤害()
    {
        // ⚠ 回归锁：原版 `Hook.ModifyDamage` 是 `num *= 返回值`（默认 1m）。
        // 2026-12-04 r435 首次实机返回了"翻倍后的伤害" ⇒ 伤害平方 + 逐监听器连乘 ⇒ 意图刷新溢出
        // ⇒ `turn loop died`（r436 修）。
        Assert.Multiple(() =>
        {
            Assert.That(FourElementsPolicy.ResolveDamageMultiplier(false, false), Is.EqualTo(1m), "与怒无关 ⇒ 1 倍");
            Assert.That(FourElementsPolicy.ResolveDamageMultiplier(true, false), Is.EqualTo(2m), "造成 ⇒ 2 倍");
            Assert.That(FourElementsPolicy.ResolveDamageMultiplier(false, true), Is.EqualTo(2m), "承受 ⇒ 2 倍");
            Assert.That(FourElementsPolicy.ResolveDamageMultiplier(true, true), Is.EqualTo(2m),
                "自己打自己仍只 2 倍（乘一次），不能叠加成 4 倍");
        });
    }

    [Test]
    public void 哀优先变掉最平庸的牌()
    {
        // Transform 档：打击 → 防御 → 其余；诅咒/状态垫底（但不会被剔除）。
        WakuuCardKind[] kinds =
        {
            WakuuCardKind.Curse,
            WakuuCardKind.BasicDefend,
            WakuuCardKind.BasicStrike,
            WakuuCardKind.Other,
        };

        Assert.That(FourElementsSorrowPicking.PickWorstIndex(kinds), Is.EqualTo(2), "打击最该变掉");

        WakuuCardKind[] onlyStatus = { WakuuCardKind.Status, WakuuCardKind.Curse };
        int index = FourElementsSorrowPicking.PickWorstIndex(onlyStatus);
        Assert.That(index, Is.InRange(0, 1), "只剩状态/诅咒时仍能选出一张（【悲伤】可再变【悲伤】）");

        Assert.That(FourElementsSorrowPicking.PickWorstIndex(System.Array.Empty<WakuuCardKind>()), Is.EqualTo(-1));
    }
}

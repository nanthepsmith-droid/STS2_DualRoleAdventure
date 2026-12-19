using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 原版预览管线复用（2026-12-19）的纯数学口径测试：
/// 有效血量 = 当前血 + 格挡（先扣格挡再扣血）、每段 `(int)` 截断、小数段数上取整、总伤害防溢出。
/// </summary>
[TestFixture]
public class WakuuDamageMathTests
{
    [Test]
    public void 击杀所需伤害_等于当前血加格挡()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WakuuDamageMath.RequiredDamage(currentHp: 20, block: 5), Is.EqualTo(25));
            Assert.That(WakuuDamageMath.RequiredDamage(currentHp: 20, block: 0), Is.EqualTo(20));
            Assert.That(WakuuDamageMath.RequiredDamage(currentHp: -3, block: 5), Is.EqualTo(5));
            Assert.That(WakuuDamageMath.RequiredDamage(currentHp: 5, block: -2), Is.EqualTo(5));
        });
    }

    [Test]
    public void 斩杀判据_带格挡需要先打穿格挡_旧口径血减格挡不再成立()
    {
        Assert.Multiple(() =>
        {
            // 20 血 5 格挡：15 伤按旧口径（20-5=15）会误判可斩杀；实际 15 伤只打掉 5 格挡 + 10 血，剩 10 血。
            Assert.That(WakuuDamageMath.CanKillWithDamage(15, currentHp: 20, block: 5), Is.False);
            Assert.That(WakuuDamageMath.CanKillWithDamage(24, currentHp: 20, block: 5), Is.False);
            Assert.That(WakuuDamageMath.CanKillWithDamage(25, currentHp: 20, block: 5), Is.True);
            // 0 伤害不能斩杀。
            Assert.That(WakuuDamageMath.CanKillWithDamage(0, currentHp: 0, block: 0), Is.False);
        });
    }

    [Test]
    public void 每段伤害截断_与原版显示值同口径_负数归零()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WakuuDamageMath.PerHitFromDecimal(6.75m), Is.EqualTo(6));
            Assert.That(WakuuDamageMath.PerHitFromDecimal(9m), Is.EqualTo(9));
            Assert.That(WakuuDamageMath.PerHitFromDecimal(0.9m), Is.EqualTo(0));
            Assert.That(WakuuDamageMath.PerHitFromDecimal(-5m), Is.EqualTo(0));
        });
    }

    [Test]
    public void 总伤害_每段乘段数_防溢出()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WakuuDamageMath.TotalDamage(perHitDamage: 6, hits: 3), Is.EqualTo(18));
            Assert.That(WakuuDamageMath.TotalDamage(perHitDamage: 6, hits: 0), Is.EqualTo(0));
            Assert.That(WakuuDamageMath.TotalDamage(perHitDamage: 0, hits: 3), Is.EqualTo(0));
            Assert.That(WakuuDamageMath.TotalDamage(perHitDamage: -1, hits: 3), Is.EqualTo(0));
            Assert.That(WakuuDamageMath.TotalDamage(perHitDamage: int.MaxValue, hits: 2), Is.EqualTo(int.MaxValue));
        });
    }

    [Test]
    public void 段数取整_小数段数上取整_对齐原版命中循环()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WakuuDamageMath.HitsFromDecimal(3m), Is.EqualTo(3));
            Assert.That(WakuuDamageMath.HitsFromDecimal(2.1m), Is.EqualTo(3));
            Assert.That(WakuuDamageMath.HitsFromDecimal(0.5m), Is.EqualTo(1));
            Assert.That(WakuuDamageMath.HitsFromDecimal(0m), Is.EqualTo(0));
            Assert.That(WakuuDamageMath.HitsFromDecimal(-1m), Is.EqualTo(0));
        });
    }
}

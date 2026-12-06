using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 攻击/格挡 hook 修正纯函数测试（r453 方案 A1）。
///
/// 口径来源：0.114 反编译源码
/// `VulnerablePower.DamageIncrease = 1.5` / `WeakPower.DamageDecrease = 0.75` / `FrailPower = 0.75`，
/// 结算顺序「(卡面 + 力量) × 乘法修正」，并按原版 `(int)` **每段截断**。
/// </summary>
[TestFixture]
public class WakuuCombatModifiersTests
{
    [Test]
    public void 单段伤害_没有修正时等于旧口径()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                WakuuCombatModifiers.AttackPerHit(enchantedDamage: 6, strength: 2, attackerWeak: false, targetVulnerable: false),
                Is.EqualTo(8));
            Assert.That(
                WakuuCombatModifiers.AttackPerHit(enchantedDamage: 0, strength: 3, attackerWeak: false, targetVulnerable: false),
                Is.EqualTo(3));
        });
    }

    [Test]
    public void 单段伤害_虚弱乘四分之三_按截断向下取整()
    {
        Assert.Multiple(() =>
        {
            // 8 × 0.75 = 6
            Assert.That(
                WakuuCombatModifiers.AttackPerHit(enchantedDamage: 8, strength: 0, attackerWeak: true, targetVulnerable: false),
                Is.EqualTo(6));
            // 5 × 0.75 = 3.75 ⇒ 3（原版 (int) 截断，不四舍五入）
            Assert.That(
                WakuuCombatModifiers.AttackPerHit(enchantedDamage: 5, strength: 0, attackerWeak: true, targetVulnerable: false),
                Is.EqualTo(3));
        });
    }

    [Test]
    public void 单段伤害_易伤乘一点五_按截断向下取整()
    {
        Assert.Multiple(() =>
        {
            // 6 × 1.5 = 9
            Assert.That(
                WakuuCombatModifiers.AttackPerHit(enchantedDamage: 6, strength: 0, attackerWeak: false, targetVulnerable: true),
                Is.EqualTo(9));
            // 5 × 1.5 = 7.5 ⇒ 7
            Assert.That(
                WakuuCombatModifiers.AttackPerHit(enchantedDamage: 5, strength: 0, attackerWeak: false, targetVulnerable: true),
                Is.EqualTo(7));
        });
    }

    [Test]
    public void 单段伤害_既虚弱又易伤_两个乘法都生效()
    {
        // (4 + 2) × 0.75 × 1.5 = 6.75 ⇒ 6
        Assert.That(
            WakuuCombatModifiers.AttackPerHit(enchantedDamage: 4, strength: 2, attackerWeak: true, targetVulnerable: true),
            Is.EqualTo(6));
    }

    [Test]
    public void 单段伤害_负力量与负数输入不会变成负数()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                WakuuCombatModifiers.AttackPerHit(enchantedDamage: 3, strength: -9, attackerWeak: false, targetVulnerable: false),
                Is.EqualTo(0));
            Assert.That(
                WakuuCombatModifiers.AttackPerHit(enchantedDamage: -5, strength: 0, attackerWeak: true, targetVulnerable: true),
                Is.EqualTo(0));
        });
    }

    [Test]
    public void 格挡_脆弱乘四分之三_按截断向下取整()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WakuuCombatModifiers.BlockGain(enchantedBlock: 5, dexterity: 3, ownerFrail: false), Is.EqualTo(8));
            // (5 + 3) × 0.75 = 6
            Assert.That(WakuuCombatModifiers.BlockGain(enchantedBlock: 5, dexterity: 3, ownerFrail: true), Is.EqualTo(6));
            // 5 × 0.75 = 3.75 ⇒ 3
            Assert.That(WakuuCombatModifiers.BlockGain(enchantedBlock: 5, dexterity: 0, ownerFrail: true), Is.EqualTo(3));
            // 负数输入不为负
            Assert.That(WakuuCombatModifiers.BlockGain(enchantedBlock: 0, dexterity: -4, ownerFrail: true), Is.EqualTo(0));
        });
    }

    // ------------------------------------------------------------------
    // 2026-12-06 追加：活力（每段加成） + 钢笔尖（第 10 张攻击牌 ×2）
    // ------------------------------------------------------------------

    [Test]
    public void 活力_与力量一样是加法_且按段作用于每段()
    {
        Assert.Multiple(() =>
        {
            // 单段：3 + 活力 6 = 9
            Assert.That(
                WakuuCombatModifiers.AttackPerHit(enchantedDamage: 3, strength: 0, attackerWeak: false, targetVulnerable: false, vigor: 6),
                Is.EqualTo(9));
            // 多段牌由调用方乘段数（每段 9 ⇒ 3 段 27）：单段 3 点牌吃活力，比单段 8 点牌更划算
            Assert.That(
                WakuuCombatModifiers.AttackPerHit(enchantedDamage: 8, strength: 0, attackerWeak: false, targetVulnerable: false, vigor: 6),
                Is.EqualTo(14));
        });
    }

    [Test]
    public void 钢笔尖_翻倍在乘法修正之后_按截断向下取整()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                WakuuCombatModifiers.AttackPerHit(enchantedDamage: 5, strength: 0, attackerWeak: false, targetVulnerable: false, damageDoubled: true),
                Is.EqualTo(10));
            // (4 + 1) × 0.75 × 1.5 × 2 = 11.25 ⇒ 11
            Assert.That(
                WakuuCombatModifiers.AttackPerHit(
                    enchantedDamage: 4,
                    strength: 1,
                    attackerWeak: true,
                    targetVulnerable: true,
                    damageDoubled: true),
                Is.EqualTo(11));
        });
    }
}

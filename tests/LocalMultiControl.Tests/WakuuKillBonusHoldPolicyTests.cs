#nullable enable
using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 2026-12-05 用户口径 D：斩杀收益牌留到能斩杀再打。
/// ① 致死线照打 / ② 所有席位都留 / ③ 只剩它也留 / ④ 只有带【消耗】的牌才留。
/// </summary>
[TestFixture]
public class WakuuKillBonusHoldPolicyTests
{
    [Test]
    public void 消耗牌斩不掉就留()
    {
        Assert.That(
            WakuuKillBonusHoldPolicy.ShouldHold(
                hasKillBonus: true, isAttack: true, consumes: true,
                estimatedDamage: 8, targetEffectiveHp: 20, lethalDanger: false),
            Is.True);
    }

    [Test]
    public void 不消耗的斩杀牌照打()
    {
        // 口径 ④：不消耗 ⇒ 打掉还能再抽回来，不留（同参数只把 consumes 换 false）。
        // 判定层拿到的是"当前关键字"：附魔【灵魂之力】`SoulsPower` 会 `RemoveKeyword(Exhaust)`，
        // 被它去掉消耗的狂宴 / 狩猎到这里就是 consumes=false，必须照打（不能按卡名判断）。
        Assert.That(
            WakuuKillBonusHoldPolicy.ShouldHold(
                hasKillBonus: true, isAttack: true, consumes: false,
                estimatedDamage: 8, targetEffectiveHp: 20, lethalDanger: false),
            Is.False);
    }

    [Test]
    public void 能斩杀就交()
    {
        // 正好等于有效血 = 能斩杀（>=）。
        Assert.That(
            WakuuKillBonusHoldPolicy.ShouldHold(
                hasKillBonus: true, isAttack: true, consumes: true,
                estimatedDamage: 20, targetEffectiveHp: 20, lethalDanger: false),
            Is.False);
        Assert.That(WakuuKillBonusHoldPolicy.CanKill(21, 20), Is.True);
        Assert.That(WakuuKillBonusHoldPolicy.CanKill(19, 20), Is.False);
    }

    [Test]
    public void 场上没有可斩目标也算斩不掉()
    {
        // targetEffectiveHp = -1（没有非爪牙敌人 / 全都免伤）⇒ 留。
        Assert.That(WakuuKillBonusHoldPolicy.CanKill(999, -1), Is.False);
        Assert.That(
            WakuuKillBonusHoldPolicy.ShouldHold(
                hasKillBonus: true, isAttack: true, consumes: true,
                estimatedDamage: 999, targetEffectiveHp: -1, lethalDanger: false),
            Is.True);
    }

    [Test]
    public void 致死线例外照打()
    {
        Assert.That(
            WakuuKillBonusHoldPolicy.ShouldHold(
                hasKillBonus: true, isAttack: true, consumes: true,
                estimatedDamage: 3, targetEffectiveHp: 40, lethalDanger: true),
            Is.False);
    }

    [Test]
    public void 非斩杀牌与非攻击牌都不受这条规则影响()
    {
        Assert.That(
            WakuuKillBonusHoldPolicy.ShouldHold(
                hasKillBonus: false, isAttack: true, consumes: true,
                estimatedDamage: 3, targetEffectiveHp: 40, lethalDanger: false),
            Is.False);
        Assert.That(
            WakuuKillBonusHoldPolicy.ShouldHold(
                hasKillBonus: true, isAttack: false, consumes: true,
                estimatedDamage: 0, targetEffectiveHp: 40, lethalDanger: false),
            Is.False);
    }

    [Test]
    public void 试算斩杀结论直接传给留牌判据()
    {
        Assert.Multiple(() =>
        {
            // 原版试算（WasTargetKilled）说能斩杀 ⇒ 立即交出去。
            Assert.That(
                WakuuKillBonusHoldPolicy.ShouldHold(
                    hasKillBonus: true, isAttack: true, consumes: true, canKill: true, lethalDanger: false),
                Is.False);
            // 试算说斩不掉 ⇒ 留。
            Assert.That(
                WakuuKillBonusHoldPolicy.ShouldHold(
                    hasKillBonus: true, isAttack: true, consumes: true, canKill: false, lethalDanger: false),
                Is.True);
            // 致死线仍然优先照打。
            Assert.That(
                WakuuKillBonusHoldPolicy.ShouldHold(
                    hasKillBonus: true, isAttack: true, consumes: true, canKill: true, lethalDanger: true),
                Is.False);
        });
    }
}

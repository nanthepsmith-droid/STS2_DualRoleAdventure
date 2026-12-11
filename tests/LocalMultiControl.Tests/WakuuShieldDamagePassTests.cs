using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 【我挡】「只在实结算遍动格挡」标记的纯逻辑测试（r460 / 适配 0.115）。
///
/// 背景：0.115 的 `CreatureCmd.Damage` 会把 `GetDamageResults` 算两遍（预检 + `BeforeDamageReceived` 之后重算），
/// 而《我挡》的格挡结算带副作用 ⇒ 两遍都吃格挡会让承伤者白挨一下。
/// 标记的语义只有两点：进结算遍 = true、走完 apply = false，且必须能重复进出（多段攻击/多敌人）。
/// </summary>
[TestFixture]
public class WakuuShieldDamagePassTests
{
    [SetUp]
    public void 每个用例都从预检态开始()
    {
        WakuuShieldDamagePass.EndSettlementPass();
    }

    [Test]
    public void 默认是预检态()
    {
        Assert.That(WakuuShieldDamagePass.IsSettlementPass, Is.False);
    }

    [Test]
    public void 进了结算遍才是结算态()
    {
        WakuuShieldDamagePass.EnterSettlementPass();
        Assert.That(WakuuShieldDamagePass.IsSettlementPass, Is.True);
    }

    [Test]
    public void apply之后回到预检态()
    {
        WakuuShieldDamagePass.EnterSettlementPass();
        WakuuShieldDamagePass.EndSettlementPass();
        Assert.That(WakuuShieldDamagePass.IsSettlementPass, Is.False);
    }

    [Test]
    public void 多段攻击可以反复进出()
    {
        for (int i = 0; i < 3; i++)
        {
            Assert.That(WakuuShieldDamagePass.IsSettlementPass, Is.False, $"第 {i + 1} 段预检态");
            WakuuShieldDamagePass.EnterSettlementPass();
            Assert.That(WakuuShieldDamagePass.IsSettlementPass, Is.True, $"第 {i + 1} 段结算态");
            WakuuShieldDamagePass.EndSettlementPass();
        }
    }
}

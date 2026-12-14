using LocalMultiControl.Scripts.Runtime;

using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 2026-12-14 r475（P3 SL 第二版）：「读档期间严格吞输入」的判据。
///
/// 闸门一挂上玩家就完全没法操作 ⇒ 两条硬要求：① 节点不在树上时不许再吞（免得黑屏又没有输入）；
/// ② 超时一定要自动解除（异常路径漏了 `End` 也不能把玩家永久锁死）。
/// </summary>
[TestFixture]
public class InputSwallowPolicyTests
{
    [Test]
    public void 闸门生效且节点在树上时才吞事件()
    {
        Assert.That(InputSwallowPolicy.ShouldSwallow(guardActive: true, nodeInTree: true), Is.True);
        Assert.That(InputSwallowPolicy.ShouldSwallow(guardActive: false, nodeInTree: true), Is.False);
        Assert.That(InputSwallowPolicy.ShouldSwallow(guardActive: true, nodeInTree: false), Is.False);
        Assert.That(InputSwallowPolicy.ShouldSwallow(guardActive: false, nodeInTree: false), Is.False);
    }

    [Test]
    public void 未到上限不算超时()
    {
        Assert.That(InputSwallowPolicy.HasTimedOut(1_000, 1_000), Is.False);
        Assert.That(InputSwallowPolicy.HasTimedOut(1_000, 1_000 + InputSwallowPolicy.MaxSwallowMs - 1), Is.False);
    }

    [Test]
    public void 到上限即超时()
    {
        Assert.That(InputSwallowPolicy.HasTimedOut(1_000, 1_000 + InputSwallowPolicy.MaxSwallowMs), Is.True);
        Assert.That(InputSwallowPolicy.HasTimedOut(1_000, 1_000 + InputSwallowPolicy.MaxSwallowMs + 5), Is.True);
    }

    [Test]
    public void 上限可显式传入()
    {
        Assert.That(InputSwallowPolicy.HasTimedOut(0, 499, maxMs: 500), Is.False);
        Assert.That(InputSwallowPolicy.HasTimedOut(0, 500, maxMs: 500), Is.True);
        // 上限 <= 0 一律不超时（关掉安全阀；只在单测里用）。
        Assert.That(InputSwallowPolicy.HasTimedOut(0, long.MaxValue / 2, maxMs: 0), Is.False);
    }

    [Test]
    public void 时钟回绕时不提前放开()
    {
        // now < started（`Time.GetTicksMsec` 回绕 / 计数被重置）⇒ 按"没过期"处理。
        Assert.That(InputSwallowPolicy.HasTimedOut(startedAtMs: 5_000, nowMs: 10), Is.False);
    }
}

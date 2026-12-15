using System.Threading.Tasks;

using LocalMultiControl.Scripts.Runtime;

using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// r477 回归（待查-20）：**全局选择器闸门必须与租约账本同源复位，不能死等**。
///
/// 实机事故（2026-12-15）：上一场战斗在战神出牌途中结束 ⇒ 出牌循环的 finally 永不执行 ⇒
/// 静态只读 <c>SemaphoreSlim(1,1)</c> 被死任务永久占住；换战斗复位只清了租约账本没动闸门 ⇒
/// 下一场战神轮到自己时在 <c>WaitAsync()</c> 上死等，结束回合门差一席、整场推不动。
/// 修法：闸门按「代」管理（复位换代作废旧闸门 + 等待者改排新闸门），等待带疑似死等探针与超时放行。
/// </summary>
[TestFixture]
public class SelectorScopeGateBoxTests
{
    private static long Now() => System.Environment.TickCount64;

    [Test]
    public async Task 串行进入_释放后下一个才能进入()
    {
        SelectorScopeGateBox box = new SelectorScopeGateBox();

        SelectorScopeGateBox.Ticket first = await box.EnterAsync(Now);
        Assert.That(first.Held, Is.True);
        Assert.That(first.TimedOut, Is.False);

        Task<SelectorScopeGateBox.Ticket> secondTask = box.EnterAsync(Now);
        await Task.Delay(100);
        Assert.That(secondTask.IsCompleted, Is.False, "前一个还没释放，后一个必须继续排队");

        first.Release();
        SelectorScopeGateBox.Ticket second = await secondTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(second.Held, Is.True);

        // 重复归还必须无害（幂等不炸，也不把闸门计数搞坏）。
        Assert.That(second.Release, Throws.Nothing);
        Assert.That(second.Release, Throws.Nothing);
    }

    [Test]
    public async Task 复位换代_作废旧持有者并让新席位立刻进入()
    {
        SelectorScopeGateBox box = new SelectorScopeGateBox();

        // 模拟"死在出牌作用域里的旧任务"：占到闸门后再也不释放。
        SelectorScopeGateBox.Ticket dead = await box.EnterAsync(Now);
        Assert.That(dead.Held, Is.True);

        int previousGeneration = box.Rotate(out bool wasHeld);
        Assert.That(wasHeld, Is.True, "作废时旧闸门正被占用，复位日志要能点名");
        Assert.That(box.GenerationNumber, Is.EqualTo(previousGeneration + 1));

        SelectorScopeGateBox.Ticket fresh = await box.EnterAsync(Now).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(fresh.Held, Is.True, "复位后新席位必须能立刻拿到新闸门，不能死等被死任务占住的旧闸门");
        Assert.That(fresh.GenerationNumber, Is.EqualTo(previousGeneration + 1));

        // 死任务"诈尸"归还旧票据：只动被作废的旧对象，不影响新闸门。
        dead.Release();
        Task<SelectorScopeGateBox.Ticket> thirdTask = box.EnterAsync(Now);
        await Task.Delay(100);
        Assert.That(thirdTask.IsCompleted, Is.False, "新闸门仍应被 fresh 持有");

        fresh.Release();
        SelectorScopeGateBox.Ticket third = await thirdTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(third.Held, Is.True);
        third.Release();
    }

    [Test]
    public async Task 复位换代_旧等待者被取消后改排新闸门()
    {
        SelectorScopeGateBox box = new SelectorScopeGateBox();

        SelectorScopeGateBox.Ticket dead = await box.EnterAsync(Now);
        Task<SelectorScopeGateBox.Ticket> waiterTask = box.EnterAsync(Now);
        await Task.Delay(100);
        Assert.That(waiterTask.IsCompleted, Is.False);

        box.Rotate(out _);

        SelectorScopeGateBox.Ticket waiter = await waiterTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(waiter.Held, Is.True, "旧代的等待者被取消后应改排新闸门并进入");
        Assert.That(waiter.GenerationNumber, Is.EqualTo(1));

        waiter.Release();
        dead.Release();
    }

    [Test]
    public async Task 闸门未占用时换代也是无害的()
    {
        SelectorScopeGateBox box = new SelectorScopeGateBox();
        int before = box.GenerationNumber;

        box.Rotate(out bool wasHeld);

        Assert.That(wasHeld, Is.False);
        Assert.That(box.GenerationNumber, Is.EqualTo(before + 1));

        SelectorScopeGateBox.Ticket ticket = await box.EnterAsync(Now);
        Assert.That(ticket.Held, Is.True);
        ticket.Release();
    }

    [Test]
    public async Task 等太久发疑似死等探针_超时后放行()
    {
        SelectorScopeGateBox box = new SelectorScopeGateBox();
        SelectorScopeGateBox.Ticket holder = await box.EnterAsync(Now);

        long fakeNow = 0;
        long suspiciousAt = -1;
        Task<SelectorScopeGateBox.Ticket> waitingTask = box.EnterAsync(
            () => fakeNow,
            waitedMs => suspiciousAt = waitedMs);

        await Task.Delay(50);
        fakeNow = SelectorScopeGateBox.SuspiciousWaitMs;
        await Task.Delay(700);
        Assert.That(suspiciousAt, Is.EqualTo(SelectorScopeGateBox.SuspiciousWaitMs), "等待超过阈值必须打一次疑似死等探针");

        fakeNow = SelectorScopeGateBox.WaitTimeoutMs;
        SelectorScopeGateBox.Ticket timedOut = await waitingTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(timedOut.TimedOut, Is.True);
        Assert.That(timedOut.Held, Is.False, "超时放行不占闸门（按并发档语义继续）");

        // 超时放行票据归还是空操作；之后持有者正常释放，新席位仍能拿到闸门。
        Assert.That(timedOut.Release, Throws.Nothing);
        holder.Release();
        SelectorScopeGateBox.Ticket next = await box.EnterAsync(Now).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(next.Held, Is.True);
        next.Release();
    }
}

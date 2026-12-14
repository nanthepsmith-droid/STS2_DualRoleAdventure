using LocalMultiControl.Scripts.Runtime;

using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// r476：托管出牌熔断时，哪些原因**不算**流程阻塞信号。
///
/// 起因 = r475 局实机：原地读档拆局后，旧局的瓦库出牌循环下一轮熔断于
/// `combat-not-in-progress(CombatManager.IsInProgress=false)`，这一条被记进刚清空的台账 ⇒
/// 「进局复位自检」报 `残留: flow-block-signals=1, flow-block-dedupe=1, flow-block-window=set`（假正例）。
/// </summary>
[TestFixture]
public class FlowBlockSignalPolicyTests
{
    [Test]
    public void 拆局与结算类原因不记信号()
    {
        Assert.That(FlowBlockSignalPolicy.ShouldRecordAutoplaySkip("run-not-in-progress"), Is.False);
        Assert.That(FlowBlockSignalPolicy.ShouldRecordAutoplaySkip("combat-over-or-ending"), Is.False);
        Assert.That(FlowBlockSignalPolicy.ShouldRecordAutoplaySkip("combat-not-in-progress"), Is.False);
        Assert.That(
            FlowBlockSignalPolicy.ShouldRecordAutoplaySkip("combat-not-in-progress(CombatManager.IsInProgress=false)"),
            Is.False);
    }

    [Test]
    public void 真正的阻塞原因照旧记()
    {
        Assert.That(FlowBlockSignalPolicy.ShouldRecordAutoplaySkip("sync-NotPlayPhase"), Is.True);
        Assert.That(FlowBlockSignalPolicy.ShouldRecordAutoplaySkip("sync-EnemyTurn"), Is.True);
        Assert.That(FlowBlockSignalPolicy.ShouldRecordAutoplaySkip("side-Enemy"), Is.True);
        Assert.That(FlowBlockSignalPolicy.ShouldRecordAutoplaySkip("not-part-of-this-turn"), Is.True);
        // 前缀只认 `combat-not-in-progress`，别把别的 `combat-*` 顺带吞掉。
        Assert.That(FlowBlockSignalPolicy.ShouldRecordAutoplaySkip("combat-something-else"), Is.True);
    }

    [Test]
    public void 空原因按阻塞处理()
    {
        // 判据拿不到原因时宁可多记一条（诊断信息不丢），也不静默吞掉。
        Assert.That(FlowBlockSignalPolicy.ShouldRecordAutoplaySkip(null), Is.True);
        Assert.That(FlowBlockSignalPolicy.ShouldRecordAutoplaySkip(string.Empty), Is.True);
    }
}

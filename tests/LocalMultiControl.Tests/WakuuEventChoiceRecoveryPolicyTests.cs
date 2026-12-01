using LocalMultiControl.Scripts.Runtime;

using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// r420 事件自动选择执行失败的兜底判据。
///
/// 钉住两条硬口径：
/// ① 本地席位的事件必须等事件房间就位再自动选（否则 `NEventRoom.Instance` 为 null ⇒ NRE ⇒ 选项被标记已选却永远推不动）；
/// ② 选项已被标记选择却仍停在事件里 ⇒ 必须按原版故障收尾（FinishAfterFault），不能空转。
/// </summary>
[TestFixture]
public class WakuuEventChoiceRecoveryPolicyTests
{
    [Test]
    public void 选项已标记选择且事件未结束才需要故障收尾()
    {
        Assert.That(WakuuEventChoiceRecoveryPolicy.ShouldFinishAfterFault(eventFinished: false, optionWasChosen: true), Is.True);
        Assert.That(WakuuEventChoiceRecoveryPolicy.ShouldFinishAfterFault(eventFinished: true, optionWasChosen: true), Is.False);
        Assert.That(WakuuEventChoiceRecoveryPolicy.ShouldFinishAfterFault(eventFinished: false, optionWasChosen: false), Is.False);
    }

    [Test]
    public void 本地席位且房间还没显示这个事件时要等待()
    {
        Assert.That(WakuuEventChoiceRecoveryPolicy.ShouldWaitForEventRoom(
            ownerIsLocal: true, roomShowsThisEvent: false, eventFinished: false), Is.True);
    }

    [Test]
    public void 房间已经显示这个事件就不等待()
    {
        Assert.That(WakuuEventChoiceRecoveryPolicy.ShouldWaitForEventRoom(
            ownerIsLocal: true, roomShowsThisEvent: true, eventFinished: false), Is.False);
    }

    [Test]
    public void 后台席位不等待房间()
    {
        Assert.That(WakuuEventChoiceRecoveryPolicy.ShouldWaitForEventRoom(
            ownerIsLocal: false, roomShowsThisEvent: false, eventFinished: false), Is.False);
    }

    [Test]
    public void 事件已结束不等待房间()
    {
        Assert.That(WakuuEventChoiceRecoveryPolicy.ShouldWaitForEventRoom(
            ownerIsLocal: true, roomShowsThisEvent: false, eventFinished: true), Is.False);
    }

    [Test]
    public void 本页全部可选项都已标记选择时判为中毒页()
    {
        Assert.That(WakuuEventChoiceRecoveryPolicy.IsPagePoisoned(
            eventFinished: false, selectableCount: 1, unchosenSelectableCount: 0), Is.True);
        Assert.That(WakuuEventChoiceRecoveryPolicy.IsPagePoisoned(
            eventFinished: false, selectableCount: 3, unchosenSelectableCount: 0), Is.True);
    }

    [Test]
    public void 还有未选择的选项或事件已结束都不算中毒页()
    {
        Assert.That(WakuuEventChoiceRecoveryPolicy.IsPagePoisoned(
            eventFinished: false, selectableCount: 3, unchosenSelectableCount: 2), Is.False);
        Assert.That(WakuuEventChoiceRecoveryPolicy.IsPagePoisoned(
            eventFinished: true, selectableCount: 1, unchosenSelectableCount: 0), Is.False);
        Assert.That(WakuuEventChoiceRecoveryPolicy.IsPagePoisoned(
            eventFinished: false, selectableCount: 0, unchosenSelectableCount: 0), Is.False);
    }
}

using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 「离开商店」链路口径的纯逻辑测试（r461 / 适配 0.115）。
///
/// 背景：0.115 的 <c>RunManager.ExitRoom</c> 会 `await CurrentRoom.BeforeExit`，
/// 商店那条会等**全员离店**；本地多控的 2~12 个席位都是大厅里的"真人"，
/// 假席位永远不会发 <c>ExitingMerchantRoomMessage</c> ⇒ 转场永久黑屏。
/// 所以本地多控必须跳过等待，别的模式保持原版。
/// </summary>
[TestFixture]
public class LocalMerchantLeavePolicyTests
{
    [Test]
    public void 本地多控下跳过等全员离店()
    {
        Assert.That(
            LocalMerchantLeavePolicy.ShouldSkipWaitingForEveryPlayer(
                localMultiEnabled: true, singleAdventureMode: true),
            Is.True);
    }

    [Test]
    public void 没开本地多控时保持原版()
    {
        Assert.That(
            LocalMerchantLeavePolicy.ShouldSkipWaitingForEveryPlayer(
                localMultiEnabled: false, singleAdventureMode: true),
            Is.False);
    }

    [Test]
    public void 只开本地多控但不是单局同机模式时保持原版()
    {
        Assert.That(
            LocalMerchantLeavePolicy.ShouldSkipWaitingForEveryPlayer(
                localMultiEnabled: true, singleAdventureMode: false),
            Is.False);
    }

    [Test]
    public void 判据说明能区分跳过与不跳过()
    {
        Assert.That(LocalMerchantLeavePolicy.DescribeSkip(true), Does.Contain("跳过"));
        Assert.That(LocalMerchantLeavePolicy.DescribeSkip(false), Does.Contain("保持原版"));
    }
}

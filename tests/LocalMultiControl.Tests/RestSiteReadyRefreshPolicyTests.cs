using LocalMultiControl.Scripts.Runtime;

using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// r478 回归（待查-19）：火堆就绪回调在**当前席位已答完**时不能刷新选项列表。
///
/// 原版 `UpdateRestSiteOptions` 先把按钮全部 QueueFree 再按剩余选项重建；
/// 瓦库在 BeginRestSite 当场答完后 options 已清空 ⇒ 就绪回调再刷新 = 把列表清空 + 空转 7 次
/// （r454 日志：`休息区选项已刷新 ×7` → `options=0, localOptions=0`）。
/// </summary>
[TestFixture]
public class RestSiteReadyRefreshPolicyTests
{
    [Test]
    public void 选过选项的席位视为已答完()
    {
        Assert.That(RestSiteReadyRefreshPolicy.IsSeatFinished(hasChosenOption: true, localOptionCount: 3), Is.True);
    }

    [Test]
    public void 选项被清空的席位视为已答完()
    {
        Assert.That(RestSiteReadyRefreshPolicy.IsSeatFinished(hasChosenOption: false, localOptionCount: 0), Is.True);
    }

    [Test]
    public void 还有可选项的席位未答完()
    {
        Assert.That(RestSiteReadyRefreshPolicy.IsSeatFinished(hasChosenOption: false, localOptionCount: 5), Is.False);
    }

    [Test]
    public void 已答完的席位不刷新_避免清空列表()
    {
        Assert.That(RestSiteReadyRefreshPolicy.ShouldRefresh(seatFinished: true, localOptionCount: 0), Is.False);
        Assert.That(RestSiteReadyRefreshPolicy.ShouldRefresh(seatFinished: true, localOptionCount: 3), Is.False);
    }

    [Test]
    public void 未答完且还有选项才刷新()
    {
        Assert.That(RestSiteReadyRefreshPolicy.ShouldRefresh(seatFinished: false, localOptionCount: 3), Is.True);
        Assert.That(RestSiteReadyRefreshPolicy.ShouldRefresh(seatFinished: false, localOptionCount: 0), Is.False,
            "没有选项时刷新只会把列表清空，交给重试等待同步");
    }

    [Test]
    public void 已答完的席位不再空转重试()
    {
        Assert.That(
            RestSiteReadyRefreshPolicy.ShouldRetry(seatFinished: true, roomOptionCount: 0, localOptionCount: 0, attempt: 0, maxAttempts: 6),
            Is.False);
        Assert.That(
            RestSiteReadyRefreshPolicy.ShouldRetry(seatFinished: true, roomOptionCount: 0, localOptionCount: 0, attempt: 0, maxAttempts: 6),
            Is.False);
    }

    [Test]
    public void 未答完且两侧都是零_重试到上限()
    {
        Assert.That(
            RestSiteReadyRefreshPolicy.ShouldRetry(seatFinished: false, roomOptionCount: 0, localOptionCount: 0, attempt: 0, maxAttempts: 6),
            Is.True);
        Assert.That(
            RestSiteReadyRefreshPolicy.ShouldRetry(seatFinished: false, roomOptionCount: 0, localOptionCount: 0, attempt: 6, maxAttempts: 6),
            Is.False);
    }

    [Test]
    public void 有选项或有房间选项就不再重试()
    {
        Assert.That(
            RestSiteReadyRefreshPolicy.ShouldRetry(seatFinished: false, roomOptionCount: 3, localOptionCount: 0, attempt: 0, maxAttempts: 6),
            Is.False);
        Assert.That(
            RestSiteReadyRefreshPolicy.ShouldRetry(seatFinished: false, roomOptionCount: 0, localOptionCount: 2, attempt: 0, maxAttempts: 6),
            Is.False);
    }

    [Test]
    public void 已答完席位列表文本()
    {
        Assert.That(RestSiteReadyRefreshPolicy.DescribeFinishedSeats(new ulong[0]), Is.EqualTo("[]"));
        Assert.That(
            RestSiteReadyRefreshPolicy.DescribeFinishedSeats(new ulong[] { 101, 202 }),
            Is.EqualTo("[101,202]"));
    }
}

using LocalMultiControl.Scripts.Runtime;

using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 2026-12-02 用户点名 A：愚者「没有箭」时射击牌打出去不结算任何效果（原版 `TryShootArrow` 取不到箭直接
/// return），托管不该白扔一张牌和它的费用。
///
/// 判据必须与 `HasHostedPlayableCards` 同源（r429 教训），且**不猜机制**：只有明确带 `CardTag.Shoot`
/// 且此刻确实没有可用箭才跳过；认不出/读不到一律照常打。
/// </summary>
[TestFixture]
public class WakuuShootArrowPolicyTests
{
    [Test]
    public void 射击牌没有箭时跳过()
    {
        Assert.That(WakuuShootArrowPolicy.ShouldSkipForNoArrow(isShootCard: true, hasAnyArrow: false), Is.True);
    }

    [Test]
    public void 射击牌有箭时照常打()
    {
        Assert.That(WakuuShootArrowPolicy.ShouldSkipForNoArrow(isShootCard: true, hasAnyArrow: true), Is.False);
    }

    [Test]
    public void 非射击牌不受箭影响()
    {
        // 生成射击牌的牌（如 BlotOutTheSky）/ 检索射击牌的牌（如 LockedIn）本身不带 Shoot 标签，
        // 不能被这条误杀。
        Assert.That(WakuuShootArrowPolicy.ShouldSkipForNoArrow(isShootCard: false, hasAnyArrow: false), Is.False);
        Assert.That(WakuuShootArrowPolicy.ShouldSkipForNoArrow(isShootCard: false, hasAnyArrow: true), Is.False);
    }
}

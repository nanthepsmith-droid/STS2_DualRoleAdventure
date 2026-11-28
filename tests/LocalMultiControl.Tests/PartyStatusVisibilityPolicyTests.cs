using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 背景角色血条「条件常显」的判据（r410，2026-11-28）。
///
/// 口径（用户三选一里取「只显血量不满 或 格挡 &gt; 0」）：满血无格挡照旧隐藏，12 席不挤屏。
/// </summary>
[TestFixture]
public class PartyStatusVisibilityPolicyTests
{
    [Test]
    public void 只在不满足时才需要常显()
    {
        Assert.That(PartyStatusVisibilityPolicy.ShouldShow(true, true, 50, 80, 0), Is.True, "血量不满");
        Assert.That(PartyStatusVisibilityPolicy.ShouldShow(true, true, 80, 80, 5), Is.True, "满血但有格挡");
        Assert.That(PartyStatusVisibilityPolicy.ShouldShow(true, true, 50, 80, 5), Is.True, "两者都满足");
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldShow(true, true, 80, 80, 0),
            Is.False,
            "满血无格挡 ⇒ 照旧隐藏（默认口径是条件的，不是全常显）");
    }

    [Test]
    public void 开关与死亡一律不显()
    {
        Assert.That(PartyStatusVisibilityPolicy.ShouldShow(false, true, 10, 80, 9), Is.False, "开关关");
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldShow(true, false, 0, 80, 0),
            Is.False,
            "死亡不显（0/80 看起来「血量不满」，必须靠 isAlive 挡住）");
    }
}

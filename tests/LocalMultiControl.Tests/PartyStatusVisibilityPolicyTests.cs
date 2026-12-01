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

    [Test]
    public void 宠物血条只接管本地真人席位_口径与本体一致()
    {
        // 背景席位的 Osty：不满血 ⇒ 钉住（上游 v1.34「and their Osty」）
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldShowPetStatus(true, true, true, false, 10, 20, 0),
            Is.True,
            "本地真人席位的宠物、血量不满");
        // 满血但主人给了格挡（宠物自己身上有格挡）⇒ 也钉住
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldShowPetStatus(true, true, true, false, 20, 20, 6),
            Is.True,
            "满血但宠物身上有格挡");
        // 满血无格挡 ⇒ 与本体同口径照旧隐藏（12 席不挤屏）
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldShowPetStatus(true, true, true, false, 20, 20, 0),
            Is.False,
            "满血无格挡");
    }

    [Test]
    public void 宠物血条不接管战神与非本地席位()
    {
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldShowPetStatus(true, true, true, true, 10, 20, 0),
            Is.False,
            "战神（临时席位）的宠物不管");
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldShowPetStatus(true, true, false, false, 10, 20, 0),
            Is.False,
            "非本地席位的宠物不管");
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldShowPetStatus(true, false, true, false, 0, 20, 0),
            Is.False,
            "宠物死亡不显（0/20 看起来「血量不满」，必须靠 isAlive 挡住）");
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldShowPetStatus(false, true, true, false, 10, 20, 5),
            Is.False,
            "开关关");
    }

    [Test]
    public void 已经整条可见的常显血条不再重播淡入()
    {
        // 唯一该拦的组合：FromHidden + 已可见 + 不透明 + 条件常显仍成立
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldSkipReplayAnimateIn(true, true, 1f, true),
            Is.True,
            "亮着的条再播一次 AnimateIn = 先归零再淡回（闪一下）");

        // 真的从隐藏/半透明态淡入 ⇒ 必须放行（含我们自己的补显路径）
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldSkipReplayAnimateIn(true, false, 1f, true),
            Is.False,
            "不可见 ⇒ 这是正常补显");
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldSkipReplayAnimateIn(true, true, 0.5f, true),
            Is.False,
            "半透明 ⇒ 还在淡入过程中，别再插一脚");

        // 入场动画（战斗开始 / 召唤 / 复活）与「不归我们管」的条一律不动
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldSkipReplayAnimateIn(false, true, 1f, true),
            Is.False,
            "非 FromHidden 是入场动画");
        Assert.That(
            PartyStatusVisibilityPolicy.ShouldSkipReplayAnimateIn(true, true, 1f, false),
            Is.False,
            "不是条件常显的条（怪物 / 满血无格挡 / 战神）");
    }
}

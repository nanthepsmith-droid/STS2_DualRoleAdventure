using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 手动切人来源白名单（2026-12-01 r429 实机修复的验收点）。
///
/// 背景：`NoteManualSwitchToWakuu` 靠来源前缀判断"是不是玩家手动按的"。漏掉某个入口,
/// 从那里切到瓦库就会被同一个 tick 弹回（现象："第一次切视角等于没切，第二次才停住"）。
/// 这里把所有手动入口与自动化来源都钉死，避免以后新增入口又漏登记。
/// </summary>
[TestFixture]
public class WakuuManualSwitchSourcePolicyTests
{
    [TestCase("hotkey:Tab/]/R")]
    [TestCase("hotkey:seat-3")]
    [TestCase("player-state-button")]
    [TestCase("player-state-right-click")]
    [TestCase("combat-ui-down")]
    [TestCase("combat-ui-up")]
    [TestCase("gamepad:lt+right-stick-down")]
    public void 手动入口都算手动(string source)
    {
        Assert.That(WakuuManualSwitchSourcePolicy.IsManualSwitchSource(source), Is.True, source);
    }

    [TestCase("wakuu-no-playable-cards-tick")]
    [TestCase("wakuu-no-playable-cards-tick-once-per-round")]
    [TestCase("auto-end-turn-next-playable")]
    [TestCase("merged-reward-card-pick")]
    [TestCase("merged-reward-card-pick-restore")]
    [TestCase("treasure-skip-picked-player")]
    [TestCase("reward-select")]
    [TestCase("")]
    [TestCase(null)]
    public void 自动化来源不算手动(string? source)
    {
        Assert.That(WakuuManualSwitchSourcePolicy.IsManualSwitchSource(source), Is.False, source ?? "null");
    }
}

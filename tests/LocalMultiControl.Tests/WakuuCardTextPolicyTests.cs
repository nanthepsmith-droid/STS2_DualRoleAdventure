#nullable enable
using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 待查-18（2026-12-05）：斩杀收益只看**原始**卡面文本的关键词，不碰 SmartFormat。
/// </summary>
[TestFixture]
public class WakuuCardTextPolicyTests
{
    [Test]
    public void 原始文本带斩杀关键词要命中()
    {
        // 游戏 cards.json 里的原文（FEED / HAND_OF_GREED / THE_HUNT / TRAINING_STRIKE 四张）。
        Assert.That(
            WakuuCardTextPolicy.ContainsKillBonus("造成{Damage:diff()}点伤害。\n[gold]斩杀[/gold]时，永久获得{MaxHp:diff()}点最大生命值。"),
            Is.True);
        Assert.That(
            WakuuCardTextPolicy.ContainsKillBonus("造成{Damage:diff()}点伤害。\n[gold]斩杀[/gold]时，获得{Gold:diff()}[gold]金币[/gold]。"),
            Is.True);
        Assert.That(WakuuCardTextPolicy.ContainsKillBonus("斩杀"), Is.True);
    }

    [Test]
    public void 普通卡面不命中()
    {
        Assert.That(WakuuCardTextPolicy.ContainsKillBonus("造成{Damage:diff()}点伤害。"), Is.False);
        Assert.That(WakuuCardTextPolicy.ContainsKillBonus("获得{Block:diff()}点[gold]格挡[/gold]。"), Is.False);
        Assert.That(WakuuCardTextPolicy.ContainsKillBonus(string.Empty), Is.False);
        Assert.That(WakuuCardTextPolicy.ContainsKillBonus(null), Is.False);
    }
}

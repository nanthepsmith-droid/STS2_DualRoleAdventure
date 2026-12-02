using System.Collections.Generic;
using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 2026-12-01 用户口径的三条出牌倾向（纯逻辑层）：
/// ① 冰淇淋 / 佩尔之泪时的**能量保留**（<see cref="WakuuEnergyHoldPolicy"/>）；
/// ② 格挡翻倍时优先**格挡更多**的牌；
/// ③ 能斩杀**非爪牙**敌人时优先**带斩杀收益**的牌（狂宴 / 狩猎 / 贪婪之手）。
///
/// ②③ 走 <see cref="WakuuCardScoring"/>（评分与排序），断言"选中的下标"而不是分数绝对值，
/// 这样调分数量级不会把测试全打红。
/// </summary>
[TestFixture]
public class WakuuEnergyHoldPolicyTests
{
    private static WakuuHoldSituation Hold(
        WakuuEnergyRetention retention,
        int energy = 3,
        int incoming = 0,
        int hp = 70,
        int block = 0,
        int weakest = -1)
    {
        return new WakuuHoldSituation(retention, energy, incoming, hp, block, weakest);
    }

    private static WakuuHoldCard Card(
        int cost = 1,
        bool isXCost = false,
        bool isAttack = false,
        int damage = 0,
        bool gainsBlock = false,
        int block = 0,
        bool isPureBlockOnly = false)
    {
        return new WakuuHoldCard(cost, isXCost, isAttack, damage, gainsBlock, block, isPureBlockOnly);
    }

    [Test]
    public void 没有保留类遗物时一律不留()
    {
        var situation = Hold(WakuuEnergyRetention.None);
        Assert.That(WakuuEnergyHoldPolicy.ShouldHold(situation, Card(isAttack: true), out _), Is.False);
        Assert.That(WakuuEnergyHoldPolicy.ShouldHold(situation, Card(gainsBlock: true, block: 5), out _), Is.False);
    }

    [Test]
    public void 冰淇淋_零伤害攻击留着不打()
    {
        var situation = Hold(WakuuEnergyRetention.CarriesOver);
        Assert.That(
            WakuuEnergyHoldPolicy.ShouldHold(situation, Card(isAttack: true, damage: 0), out string reason),
            Is.True);
        Assert.That(reason, Does.Contain("冰淇淋"));
    }

    [Test]
    public void 冰淇淋_有伤害的攻击照常打()
    {
        var situation = Hold(WakuuEnergyRetention.CarriesOver);
        Assert.That(
            WakuuEnergyHoldPolicy.ShouldHold(situation, Card(isAttack: true, damage: 6), out _),
            Is.False);
    }

    [Test]
    public void 冰淇淋_没有来袭伤害时纯格挡牌留着不打()
    {
        var situation = Hold(WakuuEnergyRetention.CarriesOver, incoming: 0);
        Assert.That(
            WakuuEnergyHoldPolicy.ShouldHold(situation, Card(gainsBlock: true, block: 5, isPureBlockOnly: true), out _),
            Is.True);

        // 带抽牌/上状态的格挡牌不算纯浪费，照常打（否则会把有效果的牌也留住）。
        Assert.That(
            WakuuEnergyHoldPolicy.ShouldHold(situation, Card(gainsBlock: true, block: 5, isPureBlockOnly: false), out _),
            Is.False);

        var threatened = Hold(WakuuEnergyRetention.CarriesOver, incoming: 12);
        Assert.That(
            WakuuEnergyHoldPolicy.ShouldHold(threatened, Card(gainsBlock: true, block: 5, isPureBlockOnly: true), out _),
            Is.False);
    }

    [Test]
    public void 零费牌不参与能量保留判定()
    {
        var situation = Hold(WakuuEnergyRetention.CarriesOver | WakuuEnergyRetention.LeftoverBonus, energy: 1);
        Assert.That(
            WakuuEnergyHoldPolicy.ShouldHold(situation, Card(cost: 0, isAttack: true, damage: 0), out _),
            Is.False);
    }

    [Test]
    public void 佩尔之泪_花到零能量时留着不打()
    {
        var situation = Hold(WakuuEnergyRetention.LeftoverBonus, energy: 3);
        Assert.That(
            WakuuEnergyHoldPolicy.ShouldHold(situation, Card(cost: 3), out string reason),
            Is.True);
        Assert.That(reason, Does.Contain("佩尔之泪"));
    }

    [Test]
    public void 佩尔之泪_还留得下一点能量时照常打()
    {
        var situation = Hold(WakuuEnergyRetention.LeftoverBonus, energy: 3);
        Assert.That(WakuuEnergyHoldPolicy.ShouldHold(situation, Card(cost: 2), out _), Is.False);
    }

    [Test]
    public void 佩尔之泪_能斩杀时值得花光()
    {
        var situation = Hold(WakuuEnergyRetention.LeftoverBonus, energy: 2, weakest: 16);
        Assert.That(
            WakuuEnergyHoldPolicy.ShouldHold(situation, Card(cost: 2, isAttack: true, damage: 16), out _),
            Is.False);
    }

    [Test]
    public void 佩尔之泪_不来这口防御会挨很多伤害时值得花光()
    {
        // 血量 30、来袭 20（≥ 一半）⇒ 允许把最后一点能量花在格挡上。
        var situation = Hold(WakuuEnergyRetention.LeftoverBonus, energy: 1, incoming: 20, hp: 30);
        Assert.That(
            WakuuEnergyHoldPolicy.ShouldHold(situation, Card(cost: 1, gainsBlock: true, block: 8), out _),
            Is.False);
    }

    [Test]
    public void 佩尔之泪_X费牌会花光能量()
    {
        var situation = Hold(WakuuEnergyRetention.LeftoverBonus, energy: 2);
        Assert.That(
            WakuuEnergyHoldPolicy.ShouldHold(situation, Card(cost: 2, isXCost: true), out _),
            Is.True);
    }

    // ------------------------------------------------------------------
    // ② 格挡翻倍时优先高格挡牌
    // ------------------------------------------------------------------

    private static WakuuScoreSituation Situation(bool blockAmplified, int killBonusTarget = -1)
    {
        return new WakuuScoreSituation(
            playerHp: 70,
            playerMaxHp: 70,
            energy: 3,
            turnNumber: 2,
            enemyCount: 1,
            weakestEnemyEffectiveHp: 40,
            lethalDanger: false,
            allEnemiesIntangible: false,
            allEnemiesDamageImmune: false,
            blockAmplified: blockAmplified,
            killBonusTargetEffectiveHp: killBonusTarget);
    }

    private static WakuuScoreInput Block(int block, WakuuScoreRarity rarity = WakuuScoreRarity.Common)
    {
        return new WakuuScoreInput(
            WakuuScoreCardKind.Skill, 1, false, true, WakuuScoreKeywords.None,
            WakuuScoreTargetKind.Self, 0, block, rarity);
    }

    [Test]
    public void 格挡翻倍时优先格挡更高的牌()
    {
        // 不缺防御（满血）⇒ 平时按类型同分取最左；翻倍时应当改选 30 格挡那张。
        var cards = new List<WakuuScoreInput> { Block(5), Block(30, WakuuScoreRarity.Rare) };
        Assert.That(WakuuCardScoring.PickBestIndex(cards, Situation(blockAmplified: false, killBonusTarget: -1)), Is.EqualTo(0));
        Assert.That(WakuuCardScoring.PickBestIndex(cards, Situation(blockAmplified: true, killBonusTarget: -1)), Is.EqualTo(1));
    }

    // ------------------------------------------------------------------
    // ③ 斩杀收益牌
    // ------------------------------------------------------------------

    private static WakuuScoreInput Attack(int damage, bool killBonus, WakuuScoreRarity rarity = WakuuScoreRarity.Common)
    {
        return new WakuuScoreInput(
            WakuuScoreCardKind.Attack, 1, false, false, WakuuScoreKeywords.None,
            WakuuScoreTargetKind.AnyEnemy, damage, 0, rarity,
            hasNonDamageEffect: false,
            hasKillBonus: killBonus);
    }

    [Test]
    public void 能斩杀非爪牙时优先斩杀收益牌()
    {
        // 普通攻击 20 点（分更高）vs 狂宴 10 点（斩杀收益）——目标 9 点有效血时两张都能杀，
        // 应当把斩杀交给有收益的那张。
        var cards = new List<WakuuScoreInput> { Attack(20, killBonus: false), Attack(10, killBonus: true) };
        var situation = new WakuuScoreSituation(
            playerHp: 70, playerMaxHp: 70, energy: 3, turnNumber: 2, enemyCount: 1,
            weakestEnemyEffectiveHp: 9, lethalDanger: false,
            killBonusTargetEffectiveHp: 9);
        Assert.That(WakuuCardScoring.PickBestIndex(cards, situation), Is.EqualTo(1));
    }

    [Test]
    public void 打不死时不给斩杀收益加分()
    {
        var cards = new List<WakuuScoreInput> { Attack(20, killBonus: false), Attack(10, killBonus: true) };
        var situation = new WakuuScoreSituation(
            playerHp: 70, playerMaxHp: 70, energy: 3, turnNumber: 2, enemyCount: 1,
            weakestEnemyEffectiveHp: 15, lethalDanger: false,
            killBonusTargetEffectiveHp: 15);
        Assert.That(WakuuCardScoring.PickBestIndex(cards, situation), Is.EqualTo(0));
    }
}

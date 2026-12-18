using LocalMultiControl.Scripts.Runtime;

using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 2026-12-18 用户登记的瓦库托管出牌三条候选加法（TODO §候选加法 2026-12-18）的**纯逻辑**判据单测：
/// ① 【华丽收场】优先；② 条件不满足 = 打出去白费的牌跳过；③ 给队友的斩杀收益牌留血（不击杀非爪牙主敌人）。
/// </summary>
[TestFixture]
public class WakuuConditionalPlayPolicyTests
{
    // ------------------------------------------------------------------
    // ① 华丽收场优先
    // ------------------------------------------------------------------

    [Test]
    public void 华丽收场可打出且有可伤害敌人时优先()
    {
        Assert.That(
            WakuuConditionalPlayPolicy.ShouldPrioritizeGrandFinale(isGrandFinale: true, canPlay: true, hasHittableDamageableEnemy: true),
            Is.True);
    }

    [Test]
    public void 华丽收场不可打出或没有可伤害敌人时不优先()
    {
        // 抽牌堆非空 ⇒ CanPlay false
        Assert.That(
            WakuuConditionalPlayPolicy.ShouldPrioritizeGrandFinale(isGrandFinale: true, canPlay: false, hasHittableDamageableEnemy: true),
            Is.False);
        // 敌人全无实体 / 免疫 ⇒ 不值得抢着打（按普通牌处理）
        Assert.That(
            WakuuConditionalPlayPolicy.ShouldPrioritizeGrandFinale(isGrandFinale: true, canPlay: true, hasHittableDamageableEnemy: false),
            Is.False);
        // 别的牌永远不享受这条优先
        Assert.That(
            WakuuConditionalPlayPolicy.ShouldPrioritizeGrandFinale(isGrandFinale: false, canPlay: true, hasHittableDamageableEnemy: true),
            Is.False);
    }

    // ------------------------------------------------------------------
    // ② 条件不满足 = 打出去白费
    // ------------------------------------------------------------------

    [Test]
    public void 契约终结消耗牌堆达到阈值才打()
    {
        Assert.That(WakuuConditionalPlayPolicy.PactsEndConditionMet(exhaustPileCardCount: 4, requiredCards: 5), Is.False);
        Assert.That(WakuuConditionalPlayPolicy.PactsEndConditionMet(exhaustPileCardCount: 5, requiredCards: 5), Is.True);
        Assert.That(WakuuConditionalPlayPolicy.PactsEndConditionMet(exhaustPileCardCount: 6, requiredCards: 5), Is.True);
        // 阈值读不到（0）时不认（宁可照常打）
        Assert.That(WakuuConditionalPlayPolicy.PactsEndConditionMet(exhaustPileCardCount: 99, requiredCards: 0), Is.False);
    }

    [Test]
    public void 心神不宁只在它是唯一手牌时打()
    {
        Assert.That(WakuuConditionalPlayPolicy.RestlessnessConditionMet(otherCardsInHand: 0), Is.True);
        Assert.That(WakuuConditionalPlayPolicy.RestlessnessConditionMet(otherCardsInHand: 1), Is.False);
    }

    [Test]
    public void 恶魔火焰手里至少还有另一张牌才打()
    {
        Assert.That(WakuuConditionalPlayPolicy.FiendFireConditionMet(otherCardsInHand: 0), Is.False);
        Assert.That(WakuuConditionalPlayPolicy.FiendFireConditionMet(otherCardsInHand: 1), Is.True);
    }

    [Test]
    public void 急躁手上有攻击牌就不打()
    {
        Assert.That(WakuuConditionalPlayPolicy.ImpatienceConditionMet(attackCardsInHand: 0), Is.True);
        Assert.That(WakuuConditionalPlayPolicy.ImpatienceConditionMet(attackCardsInHand: 2), Is.False);
    }

    [Test]
    public void 审判目标血量不高于阈值才打()
    {
        Assert.That(WakuuConditionalPlayPolicy.JudgementTargetEligible(targetCurrentHp: 30, threshold: 30), Is.True);
        Assert.That(WakuuConditionalPlayPolicy.JudgementTargetEligible(targetCurrentHp: 31, threshold: 30), Is.False);
        Assert.That(WakuuConditionalPlayPolicy.JudgementTargetEligible(targetCurrentHp: 1, threshold: 0), Is.False);
    }

    [Test]
    public void 未掘宝石只认可赋予重放的抽牌堆卡()
    {
        Assert.That(
            WakuuConditionalPlayPolicy.HiddenGemCardEligible(hasUnplayableKeyword: false, isCurseOrQuest: false, enchantedReplayCount: 0),
            Is.True);
        Assert.That(
            WakuuConditionalPlayPolicy.HiddenGemCardEligible(hasUnplayableKeyword: true, isCurseOrQuest: false, enchantedReplayCount: 0),
            Is.False);
        Assert.That(
            WakuuConditionalPlayPolicy.HiddenGemCardEligible(hasUnplayableKeyword: false, isCurseOrQuest: true, enchantedReplayCount: 0),
            Is.False);
        Assert.That(
            WakuuConditionalPlayPolicy.HiddenGemCardEligible(hasUnplayableKeyword: false, isCurseOrQuest: false, enchantedReplayCount: 1),
            Is.False);
    }

    [Test]
    public void 计算值为零才跳过()
    {
        Assert.That(WakuuConditionalPlayPolicy.IsZeroCalculated(0m), Is.True);
        Assert.That(WakuuConditionalPlayPolicy.IsZeroCalculated(-1m), Is.True);
        Assert.That(WakuuConditionalPlayPolicy.IsZeroCalculated(0.5m), Is.False);
        Assert.That(WakuuConditionalPlayPolicy.IsZeroCalculated(7m), Is.False);
    }

    // ------------------------------------------------------------------
    // ③ 给队友的斩杀牌留血
    // ------------------------------------------------------------------

    [Test]
    public void 非爪牙主敌人且队友能斩杀才留血()
    {
        Assert.That(
            WakuuConditionalPlayPolicy.EnemyReservedForTeammateKill(isPrimaryEnemy: true, teammateKillCardCanFinishNow: true, ownerInLethalDanger: false),
            Is.True);
    }

    [Test]
    public void 爪牙致死线队友打不出或不致死都不留血()
    {
        // 爪牙（SecondaryEnemy）会跟着主敌人死，不值得为它留血
        Assert.That(
            WakuuConditionalPlayPolicy.EnemyReservedForTeammateKill(isPrimaryEnemy: false, teammateKillCardCanFinishNow: true, ownerInLethalDanger: false),
            Is.False);
        // 致死线：先活下来，不留
        Assert.That(
            WakuuConditionalPlayPolicy.EnemyReservedForTeammateKill(isPrimaryEnemy: true, teammateKillCardCanFinishNow: true, ownerInLethalDanger: true),
            Is.False);
        // 队友的斩杀牌现在打不死它：不算"能斩杀"
        Assert.That(
            WakuuConditionalPlayPolicy.EnemyReservedForTeammateKill(isPrimaryEnemy: true, teammateKillCardCanFinishNow: false, ownerInLethalDanger: false),
            Is.False);
    }

    [Test]
    public void 会打死保留目标且自己不是斩杀牌才算抢击杀()
    {
        // 普通牌打死被保留的目标 ⇒ 抢了
        Assert.That(
            WakuuConditionalPlayPolicy.WouldStealReservedKill(cardHasKillBonus: false, targetReserved: true, estimatedDamage: 12, targetEffectiveHp: 10),
            Is.True);
        // 伤害不够（留血）⇒ 不算抢
        Assert.That(
            WakuuConditionalPlayPolicy.WouldStealReservedKill(cardHasKillBonus: false, targetReserved: true, estimatedDamage: 9, targetEffectiveHp: 10),
            Is.False);
        // 目标没被保留 ⇒ 随便打
        Assert.That(
            WakuuConditionalPlayPolicy.WouldStealReservedKill(cardHasKillBonus: false, targetReserved: false, estimatedDamage: 99, targetEffectiveHp: 10),
            Is.False);
        // 本席位自己的斩杀收益牌照打（收益同样归到斩杀牌上）
        Assert.That(
            WakuuConditionalPlayPolicy.WouldStealReservedKill(cardHasKillBonus: true, targetReserved: true, estimatedDamage: 12, targetEffectiveHp: 10),
            Is.False);
    }

    [Test]
    public void 单体目标牌有安全目标就保留自己的斩杀牌永远放行()
    {
        Assert.That(WakuuConditionalPlayPolicy.HasSafeTargetForReservedKill(cardHasKillBonus: false, safeTargetCount: 1), Is.True);
        Assert.That(WakuuConditionalPlayPolicy.HasSafeTargetForReservedKill(cardHasKillBonus: false, safeTargetCount: 0), Is.False);
        Assert.That(WakuuConditionalPlayPolicy.HasSafeTargetForReservedKill(cardHasKillBonus: true, safeTargetCount: 0), Is.True);
    }
}

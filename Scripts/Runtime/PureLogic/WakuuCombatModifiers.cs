using System;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 攻击/格挡的 hook 修正（方案 A1，2026-12-06 / r453）：把**易伤 +50% / 虚弱 -25% / 脆弱 -25%** 纳入估值；
/// 2026-12-06 第二轮（r454）追加**活力（每段加成）**与**钢笔尖（第 10 张攻击牌 ×2）**。
///
/// 为什么要单独一个纯函数：原版这三项都是 `ModifyDamageMultiplicative` / `ModifyBlockMultiplicative`
/// 的**乘法**修正，和"力量/敏捷"这类加法不同 —— 结算顺序是「(卡面 + 力量) × 乘法修正」，
/// 且**每段命中各自截断**（`AttackIntent.GetSingleDamage` 里是 `(int)num`）。
/// 分成两份实现迟早漂移，所以统一收在这里，由 <see cref="WakuuCardValue"/> 调。
///
/// 取值来源（0.114 反编译源码）：
/// <list type="bullet">
/// <item>`VulnerablePower.DamageIncrease` = 1.5（目标受到的**攻击**伤害 ×1.5）；</item>
/// <item>`WeakPower.DamageDecrease` = 0.75（攻击者造成的**攻击**伤害 ×0.75）；</item>
/// <item>`FrailPower` = 0.75（目标获得的**格挡** ×0.75）。</item>
/// </list>
///
/// ⚠ 只影响估值与排序（评分大脑 / 留牌判据），**不改变任何实际结算**；
/// 无实体（每段固定 1 点）那条路刻意不过这里 —— 原版是先乘修正再被 Cap 成 1，结果恒为 1。
/// </summary>
internal static class WakuuCombatModifiers
{
    /// <summary>易伤：目标受到的攻击伤害倍率（`VulnerablePower.DamageIncrease`）。</summary>
    public const decimal VulnerableMultiplier = 1.5m;

    /// <summary>虚弱：攻击者造成的攻击伤害倍率（`WeakPower.DamageDecrease`）。</summary>
    public const decimal WeakMultiplier = 0.75m;

    /// <summary>脆弱：获得的格挡倍率（`FrailPower`）。</summary>
    public const decimal FrailMultiplier = 0.75m;

    /// <summary>钢笔尖：每第 10 张攻击牌造成的伤害倍率（`PenNib.ModifyDamageMultiplicative`）。</summary>
    public const decimal PenNibMultiplier = 2m;

    /// <summary>
    /// 单段伤害估值 = 「(卡面伤害含附魔 + 力量 + 活力) × 虚弱 × 易伤 × 钢笔尖」，按原版 `(int)` 截断、不为负。
    ///
    /// ⚠ **活力按段计**：原版 `VigorPower.ModifyDamageAdditive` 在**每一段命中**都会加一次、
    /// 整张牌结束才扣一次（`AfterAttack`）⇒ 多段攻击能把一份活力吃成 N 份（2026-12-06 用户口径）。
    /// ⚠ **钢笔尖**只在"第 10 张攻击牌"这一张上 ×2（原版 `ModifyDamageMultiplicative` 返回 2）。
    /// 多段牌由调用方再乘段数（每段各自截断，与游戏一次 `DamageCmd.Attack(每段伤害)` 对齐）。
    /// </summary>
    public static int AttackPerHit(
        int enchantedDamage,
        int strength,
        bool attackerWeak,
        bool targetVulnerable,
        int vigor = 0,
        bool damageDoubled = false)
    {
        decimal amount = Math.Max(0, enchantedDamage + strength + vigor);
        if (attackerWeak)
        {
            amount *= WeakMultiplier;
        }

        if (targetVulnerable)
        {
            amount *= VulnerableMultiplier;
        }

        if (damageDoubled)
        {
            amount *= PenNibMultiplier;
        }

        return Math.Max(0, (int)amount);
    }

    /// <summary>格挡估值 = 「(卡面格挡含附魔 + 敏捷) × 脆弱」，按原版 `(int)` 截断、不为负。</summary>
    public static int BlockGain(int enchantedBlock, int dexterity, bool ownerFrail)
    {
        decimal amount = Math.Max(0, enchantedBlock + dexterity);
        if (ownerFrail)
        {
            amount *= FrailMultiplier;
        }

        return Math.Max(0, (int)amount);
    }
}

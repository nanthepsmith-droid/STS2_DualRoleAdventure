using System;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 伤害/格挡估值的纯数学（2026-12-19 原版预览管线复用方案的落点）。
///
/// 口径来源（0.115 反编译源码 `Core/Commands/CreatureCmd.cs` / `Core/Commands/Builders/AttackCommand.cs`）：
/// <list type="bullet">
/// <item>结算顺序是**先扣格挡、再扣血** ⇒ 击杀条件 = 伤害 ≥ 当前血 + 格挡（<see cref="RequiredDamage"/>）；</item>
/// <item>原版卡面/预览显示值按 `(int)` 截断（`DynamicVar.ShownValue`）⇒ 每段各自截断后乘段数；</item>
/// <item>实际命中循环 `for (int i = 0; (decimal)i &lt; attackCount; i++)` ⇒ 小数段数上取整（<see cref="HitsFromDecimal"/>）。</item>
/// </list>
/// 这里只放不依赖游戏类型的纯函数，便于单测钉死；游戏侧 Hook 适配在 <c>WakuuCardEstimate</c>。
/// </summary>
internal static class WakuuDamageMath
{
    /// <summary>击杀一个敌人所需的总伤害：先扣格挡再扣血 ⇒ 当前血 + 格挡（均不为负）。</summary>
    public static int RequiredDamage(int currentHp, int block)
    {
        return Math.Max(0, currentHp) + Math.Max(0, block);
    }

    /// <summary>伤害是否足以击杀（伤害为正且 ≥ 当前血 + 格挡）。</summary>
    public static bool CanKillWithDamage(int estimatedDamage, int currentHp, int block)
    {
        return estimatedDamage > 0 && estimatedDamage >= RequiredDamage(currentHp, block);
    }

    /// <summary>Hook 返回的 decimal 修正后每段伤害 → 估值取整（按原版显示值 `(int)` 截断、不为负）。</summary>
    public static int PerHitFromDecimal(decimal modifiedDamage)
    {
        if (modifiedDamage <= 0m)
        {
            return 0;
        }

        return modifiedDamage >= int.MaxValue ? int.MaxValue : (int)modifiedDamage;
    }

    /// <summary>总伤害 = 每段伤害 × 段数（用 long 防溢出，再夹回 int）。</summary>
    public static int TotalDamage(int perHitDamage, int hits)
    {
        if (perHitDamage <= 0 || hits <= 0)
        {
            return 0;
        }

        long total = (long)perHitDamage * hits;
        return total > int.MaxValue ? int.MaxValue : (int)total;
    }

    /// <summary>
    /// 段数取整：原版 `AttackCommand.ExecuteInternal` 用 `for (int i = 0; (decimal)i &lt; attackCount; i++)`
    /// 循环 ⇒ 小数段数实际**上取整**；0 段仍是 0 段。
    /// </summary>
    public static int HitsFromDecimal(decimal hitCount)
    {
        if (hitCount <= 0m)
        {
            return 0;
        }

        decimal ceiling = Math.Ceiling(hitCount);
        return ceiling >= int.MaxValue ? int.MaxValue : (int)ceiling;
    }
}

using System.Collections.Generic;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 目标选择纯函数（可行性分析 §18.2.6「目标选择升级」，用户 2026-09-20 拍板实现）。
///
/// 规则（只用于 <c>vakuuBrain=scored</c> 档，不影响默认档的既有行为）：
/// ① 能击杀的敌人优先（消除威胁源，且击杀后本回合剩余伤害不再溢出到"血量第一"的敌人身上）；
/// ② 否则打**有效血量最低**的敌人（**当前血 + 格挡**最小，2026-12-19 修正；原版先扣格挡再扣血）—— 集火，尽快减少敌人数量；
/// ③ 并列时取**战斗顺序更靠前**的那个（稳定、可回归，与"最左兜底"同向）。
///
/// 为什么不用"第一个可打敌人"（旧行为）：旧行为会让伤害平摊到每个敌人身上，
/// 谁也打不死，是本项目 §21.4.2 #6 记录的明确改进点。
/// </summary>
internal static class WakuuTargetPicking
{
    /// <summary>
    /// 从敌人有效血量表里挑一个目标下标；空表返回 -1。
    /// <paramref name="estimatedDamage"/> 传"这张牌对单个目标的粗估伤害"，用于判断能否击杀。
    /// </summary>
    public static int PickEnemyIndex(IReadOnlyList<int> enemyEffectiveHp, int estimatedDamage)
    {
        if (enemyEffectiveHp == null || enemyEffectiveHp.Count == 0)
        {
            return -1;
        }

        // ① 可击杀优先（按战斗顺序取第一个能打死的）。
        for (int i = 0; i < enemyEffectiveHp.Count; i++)
        {
            if (enemyEffectiveHp[i] <= estimatedDamage)
            {
                return i;
            }
        }

        // ② 集火：有效血量最低（并列取最左）。
        int best = 0;
        for (int i = 1; i < enemyEffectiveHp.Count; i++)
        {
            if (enemyEffectiveHp[i] < enemyEffectiveHp[best])
            {
                best = i;
            }
        }

        return best;
    }

    /// <summary>
    /// 同上，但**每个敌人各自一份伤害估值**（r453 方案 A1：目标带易伤时这张牌对它的伤害 ×1.5，
    /// 同一个伤害数字套所有敌人会漏掉"现在其实能斩杀"的目标）。
    /// <paramref name="estimatedDamages"/> 与 <paramref name="enemyEffectiveHp"/> 同序；
    /// 长度不足的敌人按 0 伤害处理（不可能击杀）。
    /// </summary>
    public static int PickEnemyIndex(IReadOnlyList<int> enemyEffectiveHp, IReadOnlyList<int> estimatedDamages)
    {
        if (enemyEffectiveHp == null || enemyEffectiveHp.Count == 0)
        {
            return -1;
        }

        // ① 可击杀优先（按战斗顺序取第一个能打死的）。
        for (int i = 0; i < enemyEffectiveHp.Count; i++)
        {
            int damage = estimatedDamages != null && i < estimatedDamages.Count ? estimatedDamages[i] : 0;
            if (enemyEffectiveHp[i] <= damage)
            {
                return i;
            }
        }

        // ② 集火：有效血量最低（并列取最左）。
        int best = 0;
        for (int i = 1; i < enemyEffectiveHp.Count; i++)
        {
            if (enemyEffectiveHp[i] < enemyEffectiveHp[best])
            {
                best = i;
            }
        }

        return best;
    }

    /// <summary>
    /// 卡牌专属规则（2026-12-02 用户点名 C）：**按目标身上已有层数挑最大的那个**（例：【主宰】——
    /// 先给目标 1 层易伤，再按目标**当前**易伤层数给自己加力量 ⇒ 叠得越多收益越大）。
    /// 同层按有效血量最低（集火），再并列取战斗顺序更靠前（稳定可回归）。
    /// </summary>
    /// <param name="stackAmounts">每个候选敌人的层数（与 <paramref name="enemyEffectiveHp"/> 同序同长）。</param>
    /// <param name="enemyEffectiveHp">每个候选敌人的有效血量（= 当前血 + 格挡）。</param>
    public static int PickMaxStacksIndex(IReadOnlyList<int> stackAmounts, IReadOnlyList<int> enemyEffectiveHp)
    {
        if (stackAmounts == null || stackAmounts.Count == 0)
        {
            return -1;
        }

        int best = 0;
        for (int i = 1; i < stackAmounts.Count; i++)
        {
            if (stackAmounts[i] > stackAmounts[best])
            {
                best = i;
                continue;
            }

            if (stackAmounts[i] == stackAmounts[best]
                && i < enemyEffectiveHp.Count
                && best < enemyEffectiveHp.Count
                && enemyEffectiveHp[i] < enemyEffectiveHp[best])
            {
                best = i;
            }
        }

        return best;
    }

    /// <summary>
    /// 卡牌专属规则（2026-12-02 用户点名 B）：手牌是"吃扎穿"的牌时，**优先指向被自己的箭扎穿的敌人**。
    /// <paramref name="impaleWeights"/> 越大越值得打（普通牌 = 身上自己的箭数；【史诗取回】= 离拔箭越近越大），
    /// -1 表示没被扎穿。并列取有效血量最低（集火），再并列取战斗顺序更靠前。
    /// 一个被扎穿的都没有时返回 -1（调用方回落到通用选目标；"能斩杀"优先也由调用方先判）。
    /// </summary>
    public static int PickImpaledTargetIndex(IReadOnlyList<int> impaleWeights, IReadOnlyList<int> enemyEffectiveHp)
    {
        if (impaleWeights == null || impaleWeights.Count == 0)
        {
            return -1;
        }

        int best = -1;
        for (int i = 0; i < impaleWeights.Count; i++)
        {
            if (impaleWeights[i] < 0)
            {
                continue;
            }

            if (best < 0)
            {
                best = i;
                continue;
            }

            if (impaleWeights[i] > impaleWeights[best])
            {
                best = i;
                continue;
            }

            if (impaleWeights[i] == impaleWeights[best]
                && i < enemyEffectiveHp.Count
                && best < enemyEffectiveHp.Count
                && enemyEffectiveHp[i] < enemyEffectiveHp[best])
            {
                best = i;
            }
        }

        return best;
    }
}

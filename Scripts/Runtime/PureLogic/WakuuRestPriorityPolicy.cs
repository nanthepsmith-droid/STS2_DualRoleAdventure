using System;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 瓦库火堆（休息处）最终选择（纯逻辑枚举，便于单测与日志锚点）。
/// 顺序即 §五 决策表的档位；<see cref="AnyEnabled"/> 是"必须点一个，别让火堆卡住"的绝对兜底。
/// </summary>
internal enum WakuuRestPick
{
    None,
    Heal,
    Smith,
    Mend,
    Clone,
    Cook,
    Dig,
    Evolve,
    Hatch,
    Kindle,
    Lift,
    Restore,
    OtherGameProvided,
    ThirdParty,
    AnyEnabled,
}

/// <summary>
/// 火堆决策的输入快照（不依赖任何游戏类型）。
/// 所有布尔量都表示"该选项可用（IsEnabled 且未被标记为 broken 且来源合法）"。
/// </summary>
internal readonly record struct WakuuRestSnapshot(
    bool HasHeal,
    bool HasSmith,
    bool HasMend,
    bool HasClone,
    bool HasCook,
    bool HasDig,
    bool HasEvolve,
    bool HasHatch,
    bool HasKindle,
    bool HasLift,
    bool HasRestore,
    bool HasOtherGameProvided,
    bool HasThirdParty,
    decimal SelfHpRatio,
    decimal AllyLowestHpRatio,
    bool HasLivingAlly,
    bool EveryoneFull,
    bool HasPreferredUpgrade,
    bool HasAnyUpgrade,
    int RemovableJunkCount,
    int CloneCount,
    bool CloneOnBasicOnly,
    decimal WuppyHpRatio)
{
    /// <summary>同屏是否还有任何可点的选项（决定 null 还是兜底）。</summary>
    public bool HasAnyOption =>
        HasHeal || HasSmith || HasMend || HasClone || HasCook || HasDig || HasEvolve || HasHatch
        || HasKindle || HasLift || HasRestore || HasOtherGameProvided || HasThirdParty;
}

/// <summary>决策结果：选哪个 + 中文原因（直接进日志）。</summary>
internal readonly record struct WakuuRestDecision(WakuuRestPick Pick, string Reason);

/// <summary>
/// 瓦库火堆优先级判定表（纯函数，无游戏类型依赖）。
///
/// 2026-12-05 口径（用户拍板见 `maintenance-docs/decision-records/瓦库火堆优先级设计（待拍板）.md`）：
/// - 生存闸门：自己或队友 &lt; 50% ⇒ 救比例最低者（自己 HEAL / 队友 MEND）；
/// - 一次性质变：EVOLVE &gt; CLONE(≤1 张) &gt; HATCH；
/// - 永久成长：KINDLE &gt; LIFT &gt; CLONE(=2 张)；
/// - 牌组经营：COOK(垃圾≥2) &gt; DIG &gt; RESTORE(Wuppy≤50%) &gt; SMITH；
/// - 兜底治疗：HEAL / MEND / SMITH(含基础) / RESTORE(轻微) / CLONE(≥3 张)；
/// - 最后才碰"游戏本体但本表没列出的选项"与第三方选项。
///
/// ⚠ 两条与旧实现的区别（别改回去）：
/// 1. `CLONE` 的副本**保留 Clone 附魔** ⇒ 每次火堆张数翻倍，所以按 `CloneCount` 降档，不是固定高优先；
/// 2. Wuppy 0 血也能被 `RESTORE` 复活 ⇒ 不设"宠物保命"硬闸门，只按缺口排。
/// </summary>
internal static class WakuuRestPriorityPolicy
{
    /// <summary>治疗闸门：低于此比例才进入"救人"档（沿用 2026-09-07 拍板）。</summary>
    public const decimal HealGateRatio = WakuuRestPicking.DefaultHealthyHpRatio;

    /// <summary>宠物缺血超过一半才认为"值得花一次选择回满"。</summary>
    public const decimal RestoreValueRatio = 0.50m;

    /// <summary>克隆牌 ≤ 此值：保持"质变"档。</summary>
    public const int CloneHighMaxCount = 1;

    /// <summary>克隆牌 ≥ 此值：降到"兜底治疗"档（排在锻造之后）。</summary>
    public const int CloneDemoteMinCount = 3;

    /// <summary>克隆牌 ≥ 此值：只做绝对兜底（有任何别的可用选项就不选它）。</summary>
    public const int CloneFallbackMinCount = 5;

    /// <summary>按决策表给出选择；<see cref="WakuuRestPick.None"/> 仅当同屏没有任何可用选项。</summary>
    public static WakuuRestDecision Decide(in WakuuRestSnapshot s)
    {
        if (!s.HasAnyOption)
        {
            return new WakuuRestDecision(WakuuRestPick.None, "无可用选项");
        }

        int cloneTier = CloneTierFor(s.CloneCount, s.CloneOnBasicOnly);

        // ── T0 生存闸门：救比例最低的存活玩家（自己 HEAL / 队友 MEND）
        bool selfLow = s.SelfHpRatio < HealGateRatio;
        bool allyLow = s.HasLivingAlly && s.AllyLowestHpRatio < HealGateRatio;
        if (selfLow || allyLow)
        {
            // 只有"队友严格更低"才先 MEND；平手救自己
            bool mendFirst = s.HasMend && s.HasLivingAlly && allyLow
                && (!selfLow || s.AllyLowestHpRatio < s.SelfHpRatio);
            if (mendFirst)
            {
                return new WakuuRestDecision(
                    WakuuRestPick.Mend,
                    $"低血优先愈合队友(队友={Pct(s.AllyLowestHpRatio)}, 自己={Pct(s.SelfHpRatio)})");
            }

            if (selfLow && s.HasHeal)
            {
                return new WakuuRestDecision(WakuuRestPick.Heal, $"低血优先睡觉(自己={Pct(s.SelfHpRatio)})");
            }

            if (s.HasMend && s.HasLivingAlly)
            {
                return new WakuuRestDecision(
                    WakuuRestPick.Mend, $"低血兜底愈合队友(队友={Pct(s.AllyLowestHpRatio)})");
            }

            if (s.HasHeal && s.SelfHpRatio < 1m)
            {
                return new WakuuRestDecision(WakuuRestPick.Heal, $"低血兜底睡觉(自己={Pct(s.SelfHpRatio)})");
            }
            // 低血但没有任何治疗类选项 ⇒ 继续往下拿成长（不空转）
        }

        // ── T1 一次性质变
        if (s.HasEvolve)
        {
            return new WakuuRestDecision(WakuuRestPick.Evolve, "任务链进化");
        }

        if (cloneTier == 1 && s.HasClone)
        {
            return new WakuuRestDecision(WakuuRestPick.Clone, $"克隆核心牌(当前{Math.Max(s.CloneCount, 1)}张)");
        }

        if (s.HasHatch)
        {
            return new WakuuRestDecision(WakuuRestPick.Hatch, "孵化任务牌");
        }

        // ── T2 永久成长
        if (s.HasKindle)
        {
            return new WakuuRestDecision(WakuuRestPick.Kindle, "点燃(+1能量×5场)");
        }

        if (s.HasLift)
        {
            return new WakuuRestDecision(WakuuRestPick.Lift, "举重(+1力量永久)");
        }

        if (cloneTier == 2 && s.HasClone)
        {
            return new WakuuRestDecision(WakuuRestPick.Clone, $"克隆仍算成长(当前{s.CloneCount}张)");
        }

        // ── T3 牌组经营
        if (s.HasCook && s.RemovableJunkCount >= 2)
        {
            return new WakuuRestDecision(WakuuRestPick.Cook, $"烹饪(删2张垃圾+5血上限, 可删垃圾={s.RemovableJunkCount})");
        }

        if (s.HasDig)
        {
            return new WakuuRestDecision(WakuuRestPick.Dig, "挖掘(白嫖遗物)");
        }

        if (s.HasRestore && s.WuppyHpRatio < RestoreValueRatio)
        {
            return new WakuuRestDecision(
                WakuuRestPick.Restore, $"恢复宠物(缺血过半/复活, Wuppy={Pct(s.WuppyHpRatio)})");
        }

        if (ShouldSmith(s))
        {
            return new WakuuRestDecision(WakuuRestPick.Smith, SmithReason(s));
        }

        // ── T4 兜底治疗
        if (s.HasHeal && s.SelfHpRatio < 1m)
        {
            return new WakuuRestDecision(WakuuRestPick.Heal, $"兜底睡觉(自己={Pct(s.SelfHpRatio)})");
        }

        if (s.HasMend && s.HasLivingAlly && s.AllyLowestHpRatio < 1m)
        {
            return new WakuuRestDecision(
                WakuuRestPick.Mend, $"兜底愈合队友(队友={Pct(s.AllyLowestHpRatio)})");
        }

        if (s.HasSmith && s.HasAnyUpgrade)
        {
            return new WakuuRestDecision(WakuuRestPick.Smith, "兜底锻造(含基础牌)");
        }

        if (s.HasRestore && s.WuppyHpRatio < 1m)
        {
            return new WakuuRestDecision(WakuuRestPick.Restore, $"兜底恢复宠物(Wuppy={Pct(s.WuppyHpRatio)})");
        }

        if (cloneTier == 3 && s.HasClone)
        {
            return new WakuuRestDecision(WakuuRestPick.Clone, $"克隆降档(当前{s.CloneCount}张, 一次+{s.CloneCount}张)");
        }

        // ── T5 只做兜底：游戏本体未列选项 → 克隆过多 → 第三方
        if (s.HasOtherGameProvided)
        {
            return new WakuuRestDecision(WakuuRestPick.OtherGameProvided, "兜底(游戏本体未列选项)");
        }

        if (cloneTier >= 4 && s.HasClone)
        {
            return new WakuuRestDecision(WakuuRestPick.Clone, $"克隆兜底(当前{s.CloneCount}张)");
        }

        if (s.HasThirdParty)
        {
            return new WakuuRestDecision(WakuuRestPick.ThirdParty, "兜底(只剩第三方选项)");
        }

        // ── T6 绝对兜底：有选项就必须点一个，否则火堆永远不会完成
        if (s.HasHeal)
        {
            return new WakuuRestDecision(WakuuRestPick.Heal, "兜底睡觉(满血无更优选项)");
        }

        return new WakuuRestDecision(WakuuRestPick.AnyEnabled, "兜底(任意可用选项，保证火堆完成)");
    }

    /// <summary>克隆档位：1=质变 / 2=成长末 / 3=治疗之后 / 4=只兜底。</summary>
    internal static int CloneTierFor(int cloneCount, bool cloneOnBasicOnly)
    {
        int tier = cloneCount <= CloneHighMaxCount
            ? 1
            : cloneCount >= CloneFallbackMinCount
                ? 4
                : cloneCount >= CloneDemoteMinCount
                    ? 3
                    : 2;

        // 附魔在打击/防御上时，克隆只是复制基础牌 ⇒ 不论张数都降到"治疗之后"
        if (cloneOnBasicOnly && tier < 3)
        {
            tier = 3;
        }

        return tier;
    }

    private static bool ShouldSmith(in WakuuRestSnapshot s)
    {
        if (!s.HasSmith)
        {
            return false;
        }

        // 满血时连打击/防御也值得升；不满血时只升"非打击/防御"的牌（2026-09-07 口径）
        return s.EveryoneFull ? s.HasAnyUpgrade : s.HasPreferredUpgrade;
    }

    private static string SmithReason(in WakuuRestSnapshot s)
    {
        return s.EveryoneFull ? "锻造(满血, 含打击防御)" : "锻造(优先非打击防御)";
    }

    private static string Pct(decimal ratio)
    {
        return (ratio * 100m).ToString("0.#") + "%";
    }
}

#nullable enable

using System;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「四权之神」**纯逻辑口径**（可单测，不依赖游戏类型）。
///
/// 需求来源：`TODO.md` §待可行性分析「四权之神」（2026-12-03 登记）+ 2026-12-04 用户拍板：
/// <list type="bullet">
/// <item><b>模式</b> = 只实装 <b>1.2 死亡触发</b>：本体被打死时**消耗一次计数**、原地回到半血并爆出 4 个分身；</item>
/// <item><b>1/4 属性</b> = **血量 + 第一个遗物**（不再继承力量/敏捷/能量/卡组 —— 卡组用角色初始卡组）；</item>
/// <item><b>四色 buff 固定一一对应</b>：喜（每回合塞【喜悦】）/ 怒（伤害双倍）/ 哀（回合末变【悲伤】）/ 乐（召唤时【再生 4】）。</item>
/// </list>
///
/// ⚠ 手牌上限写死 <see cref="HandLimit"/>（= 原版 <c>CardPile.MaxCardsInHand</c>，纯逻辑里不引用游戏类型；
/// 由 `FourElementsPolicyTests` 钉住 10）。
/// </summary>
internal static class FourElementsPolicy
{
    /// <summary>一次爆出的分身数量（用户口径固定 4 个）。</summary>
    internal const int CloneCount = 4;

    /// <summary>遗物【四权之神】的初始计数（= 一次死亡触发）。</summary>
    internal const int InitialCharges = 1;

    /// <summary>计数上限（火堆增加）。</summary>
    internal const int MaxCharges = 3;

    /// <summary>火堆自定义选项一次增加的计数。</summary>
    internal const int RestChargeGain = 1;

    /// <summary>【乐】的再生层数（用户 2026-12-04 口径：召唤时获得【再生 4】，不再每回合回 1 血）。</summary>
    internal const int RegenAmount = 4;

    /// <summary>【喜】每回合塞进手牌的【喜悦】张数。</summary>
    internal const int JoyPerTurn = 1;

    /// <summary>
    /// 【怒】的伤害倍率 —— ⚠ **`ModifyDamageMultiplicative` 返回的是"倍率"不是"伤害"**
    /// （原版 Hook 里是 `num *= 返回值`，默认 `1m` 表示不改变）。
    /// 2026-12-04 首次实机就是把它写成了"翻倍后的伤害" ⇒ 伤害被平方并逐监听器连乘 ⇒
    /// 敌人意图刷新时 `(int)decimal` 溢出 ⇒ `turn loop died` 卡死（r436 修）。
    /// </summary>
    internal const decimal WrathDamageMultiplier = 2m;

    /// <summary>【怒】的倍率判据：造成或承受伤害的一方是自己 ⇒ 2 倍，否则 1 倍（= 不改变）。</summary>
    internal static decimal ResolveDamageMultiplier(bool ownerDealing, bool ownerTaking)
        => ownerDealing || ownerTaking ? WrathDamageMultiplier : 1m;

    /// <summary>原版手牌上限（`CardPile.MaxCardsInHand`）；满了就不再塞【喜悦】。</summary>
    internal const int HandLimit = 10;

    /// <summary>分身的血量 = 本体血上限 ÷ 4（向下取整，最少 1）。</summary>
    internal static int ResolveQuarterHp(int ownerMaxHp) => Math.Max(1, ownerMaxHp / CloneCount);

    /// <summary>
    /// 死亡被拦下后本体回复的血量（= 血上限的 50%，最少 1）。
    ///
    /// 为什么照蜥蜴尾巴取 50%：用户口径是"死了触发遗物这点可以参考蜥蜴尾巴之类的"，
    /// 原版 `LizardTail.AfterPreventingDeath` 就是 `Math.Max(1, MaxHp * 50%)` —— 保命后还能继续打，
    /// 否则 1 血本体被下一击带走，分身根本没机会接管。
    /// </summary>
    internal static int ResolveRescueHeal(int ownerMaxHp) => Math.Max(1, ownerMaxHp / 2);

    /// <summary>火堆加计数（越过上限按上限收）。</summary>
    internal static int ResolveChargeAfterRest(int currentCharges)
        => Math.Clamp(currentCharges + RestChargeGain, 0, MaxCharges);

    /// <summary>
    /// 死亡拦截的完整判据：功能开着 + 在战斗里 + 死的是遗物主人 + 还有计数。
    /// 任一不满足 => 交还原版死亡流程（<c>ShouldDieLate</c> 返回 true）。
    /// </summary>
    internal static bool CanPreventDeath(bool featureEnabled, bool inCombat, bool isOwner, int charges)
        => featureEnabled && inCombat && isOwner && charges > 0;

    /// <summary>火堆选项是否可用（功能开着且没到上限）。</summary>
    internal static bool CanGainRestCharge(bool featureEnabled, int charges)
        => featureEnabled && charges < MaxCharges;

    /// <summary>【喜】是否还能塞牌（手牌已满就不塞，避免挤掉/丢弃别的手牌）。</summary>
    internal static bool ShouldAddJoy(int handCount) => handCount + JoyPerTurn <= HandLimit;
}

#nullable enable

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「斩杀收益牌留到能斩杀再打」的**纯逻辑**判据（2026-12-05 用户口径 D，TODO §候选加法 D）。
///
/// <para>口径（2026-12-05 用户拍板）：
/// ① 不能斩杀**非爪牙**敌人时留在手里，等能斩杀那回合再交；
/// ② 致死线例外 —— 这回合来袭总伤害足以打穿「当前血 + 格挡」时照打，不为留牌挨死；
/// ③ 手牌只剩它时也留（用户选择"空过回合"，不白费）；
/// ④ **只有带【消耗】的牌才留**（用户 2026-12-05 追加）—— 消耗牌这一下不交就永久少了，
///    才值得等；不消耗的牌打掉还能再抽回来，照旧能打就打。</para>
///
/// <para>⚠ 它同时被「喂给大脑的候选集」与「这一席还有没有活干」（<c>HasHostedPlayableCards</c>）
/// 消费，两处必须同源 —— 否则就是 r422 那种"收口说还有牌、看门狗空转、回合永不收口"。</para>
/// </summary>
internal static class WakuuKillBonusHoldPolicy
{
    /// <summary>
    /// 这一下能不能斩杀。<paramref name="targetEffectiveHp"/> = 最薄血非爪牙敌人的有效血量
    /// （**当前血 + 格挡**，2026-12-19 修正），<c>&lt; 0</c> 表示场上没有可斩的目标（等于"斩不掉"）。
    /// </summary>
    internal static bool CanKill(int estimatedDamage, int targetEffectiveHp)
    {
        return targetEffectiveHp >= 0 && estimatedDamage >= targetEffectiveHp;
    }

    /// <summary>现在该不该把这张牌**留着不打**。</summary>
    internal static bool ShouldHold(
        bool hasKillBonus,
        bool isAttack,
        bool consumes,
        int estimatedDamage,
        int targetEffectiveHp,
        bool lethalDanger)
    {
        return ShouldHold(
            hasKillBonus,
            isAttack,
            consumes,
            canKill: CanKill(estimatedDamage, targetEffectiveHp),
            lethalDanger);
    }

    /// <summary>
    /// 同 <see cref="ShouldHold(bool, bool, bool, int, int, bool)"/>，但斩杀结论由调用方给出
    /// （2026-12-19：原版试算 `WasTargetKilled` / 格挡吸收 / 重定向已算完时直接传 <paramref name="canKill"/>）。
    /// </summary>
    internal static bool ShouldHold(
        bool hasKillBonus,
        bool isAttack,
        bool consumes,
        bool canKill,
        bool lethalDanger)
    {
        // 只有"攻击牌 + 有斩杀收益 + 带【消耗】"才谈得上留（口径 ④）；致死线时照打（口径 ②）。
        if (!hasKillBonus || !isAttack || !consumes || lethalDanger)
        {
            return false;
        }

        // 能斩杀就交；斩不掉就留（口径 ①③：只剩它时也留，由收口逻辑结束回合）。
        return !canKill;
    }
}

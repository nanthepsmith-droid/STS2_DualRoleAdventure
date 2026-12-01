namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 背景角色「血条/格挡条条件常显」的判据（r410，2026-11-28）。纯逻辑，可单测。
///
/// <para>原版对**非本地玩家**的立绘血条是「悬停才显示」（<c>NCreature._isRemotePlayerOrPet</c> +
/// <c>OnFocus/OnUnfocus</c>）⇒ 队友掉血、身上有多少格挡基本看不见。用户选的口径是**不要全常显**
/// （12 席会挤屏），只在「血量不满 **或** 格挡 &gt; 0」时才让那一条常显。</para>
///
/// <para>边界：死亡一律不显（交给原版死亡动画/尸体处理）。前台那位不归这里管 —— 原版本来就会显示它，
/// 我们只在它"不满血/有格挡"时也把条钉住（同一条判据），避免切人后条反而消失。</para>
/// </summary>
internal static class PartyStatusVisibilityPolicy
{
    internal static bool ShouldShow(bool enabled, bool isAlive, int currentHp, int maxHp, int block)
    {
        if (!enabled || !isAlive)
        {
            return false;
        }

        return currentHp < maxHp || block > 0;
    }

    /// <summary>
    /// **宠物（Osty 等）的立绘血条**是否要钉住（r418）。
    ///
    /// <para>原版的隐藏判据是 <c>_isRemotePlayerOrPet = 玩家非本机 | 宠物主人非本机</c>
    /// （<c>NCreature</c>）—— 本地多控下后台席位的 Osty 也算「非本机」⇒ 同样悬停才显示。
    /// 我们只接管**本地席位自己的**宠物；临时席位（战神）的宠物、以及非本地席位的宠物不碰。</para>
    /// </summary>
    internal static bool ShouldShowPetStatus(
        bool enabled,
        bool isAlive,
        bool ownerIsLocalSeat,
        bool ownerIsTemporarySeat,
        int currentHp,
        int maxHp,
        int block)
    {
        if (!ownerIsLocalSeat || ownerIsTemporarySeat)
        {
            return false;
        }

        // 与玩家本体同一口径：不满血 或 格挡 > 0 才显，死亡一律不显。
        return ShouldShow(enabled, isAlive, currentHp, maxHp, block);
    }

    /// <summary>
    /// 「已经整条可见」时是否该跳过一次 <c>AnimateIn(FromHidden)</c> 的重播（r427）。
    ///
    /// <para>原版 <c>AnimateIn</c> 的第一步是 <c>Modulate.A = 0</c> + 把位置推回去，再花 0.15s 淡回来；
    /// 对一条本来就亮着的常显血条来说，这一次重播等于「亮 → 消失 → 淡回」的一下闪。
    /// 只有在 <c>FromHidden</c> 且条已经可见且不透明时才拦，战斗开始/召唤的入场动画照旧。</para>
    /// </summary>
    internal static bool ShouldSkipReplayAnimateIn(bool fromHidden, bool visible, float alpha, bool keptVisible)
    {
        return fromHidden && visible && alpha >= 0.99f && keptVisible;
    }
}

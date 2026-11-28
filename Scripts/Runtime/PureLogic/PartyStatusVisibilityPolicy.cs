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
}

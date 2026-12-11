#nullable enable

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 【我挡】的「当前这一笔伤害已经过了预检」标记（游戏 0.115 起需要）。
///
/// <para><b>为什么需要</b>：0.114 的 <c>CreatureCmd.Damage</c> 只算一次 <c>GetDamageResults</c>；0.115 改成
/// <b>算两遍</b>（<c>CreatureCmd.cs:311</c> 预检 + <c>:334</c> <c>Hook.BeforeDamageReceived</c> 之后重算，
/// 第二遍的结果才是真正 apply 的）。而【我挡】的格挡结算是**带副作用**的钩子实现
/// （<c>ModifyHpLostAfterOsty</c> 里直接吃承伤者的格挡）⇒ 两遍都跑 = 格挡被吃两次，而真正掉血按第二遍
/// （格挡已被第一遍吃空）算，等于这一击的格挡**完全白费**。</para>
///
/// <para><b>口径</b>：只在**实结算那一遍**动格挡。信号来自原版流程本身 ——
/// <c>Hook.BeforeDamageReceived</c> 之后到 <c>CreatureCmd.ApplyDamageResults</c> 之间就是结算遍；
/// 而 <c>GetDamageResultsPreview</c>（伤害预览）与预检遍都不在这个窗口里 ⇒ 顺带把"预览会吃格挡"的老隐患也关掉。</para>
/// </summary>
internal static class WakuuShieldDamagePass
{
    private static bool _settlementPass;

    /// <summary>当前是否处于"真正结算"的那一遍。</summary>
    internal static bool IsSettlementPass => _settlementPass;

    /// <summary><c>Hook.BeforeDamageReceived</c> 前缀调用：进入结算遍。</summary>
    internal static void EnterSettlementPass()
    {
        _settlementPass = true;
    }

    /// <summary><c>CreatureCmd.ApplyDamageResults</c> 前缀调用：这一笔伤害走完，回到预检态。</summary>
    internal static void EndSettlementPass()
    {
        _settlementPass = false;
    }
}

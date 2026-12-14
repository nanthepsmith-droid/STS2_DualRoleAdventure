namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「托管出牌熔断」要不要记成**流程阻塞信号**（r476，纯逻辑可单测）。
///
/// 背景（r475 局实证）：原地读档拆局时，旧局的瓦库出牌循环还会跑完手上这一轮，下一次判据立刻发现
/// `combat-not-in-progress(CombatManager.IsInProgress=false)` 并熔断 —— 这**正是拆局的正常结果**，
/// 但如果照原样记进流程阻塞台账，就会在下一秒「进局复位自检」里报
/// `残留: flow-block-signals=1, flow-block-dedupe=1, flow-block-window=set`
/// （台账在 `CleanUp` 里刚清过，这条是拆局后新写进去的）⇒ 假正例，判读时会被当成"上一局状态没清干净"。
///
/// 结论：**拆局/结算导致的不可出牌不算阻塞信号**（它没有"本可以出牌却被挡住"的语义）；
/// `sync-NotPlayPhase` / `side-Enemy` / `not-part-of-this-turn` 这些才是真正的阻塞信号，照旧记。
/// </summary>
internal static class FlowBlockSignalPolicy
{
    /// <summary>
    /// 这条熔断原因是不是"战斗/局已经不在了"（拆局、结算、战斗结束）—— 这类不记流程阻塞信号。
    /// </summary>
    internal static bool IsTeardownReason(string? reason)
    {
        if (string.IsNullOrEmpty(reason))
        {
            return false;
        }

        if (reason == "run-not-in-progress" || reason == "combat-over-or-ending")
        {
            return true;
        }

        // `combat-not-in-progress(CombatManager.IsInProgress=false)`，括号里是 0.113 起的补充说明。
        return reason.StartsWith("combat-not-in-progress", System.StringComparison.Ordinal);
    }

    /// <summary>托管出牌熔断时要不要记流程阻塞信号。</summary>
    internal static bool ShouldRecordAutoplaySkip(string? reason)
    {
        return !IsTeardownReason(reason);
    }
}

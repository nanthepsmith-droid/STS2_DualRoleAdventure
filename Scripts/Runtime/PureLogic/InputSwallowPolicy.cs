namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「读档期间严格吞输入」的判据（P3 SL，r475，纯逻辑可单测）。
///
/// 背景：「重开本房 / 原地读档」整条链路是 `等写盘（最多 10s）→ 黑幕 → CleanUp → 重建会话 → LoadRun`，
/// 期间画面可能还在、暂停菜单也刚被关掉 ⇒ 玩家手一抖就可能点进房间 / 打出一张牌。
/// r473~r474 只靠 `FadeOut` 黑幕兜着（4 次实机没出事），本条把它升级成**硬闸门**：
/// 读档一开始就挂一个全屏节点吞掉鼠标 / 键盘 / 手柄，读档结束时（含失败分支）解除。
///
/// ⚠ 必须带**超时自动解除**：这条闸门一挂上玩家就完全没法操作，
/// 万一流程卡住 / 异常路径漏了 `End`，绝不允许把人永久锁死（超时后自动放开并 WARN）。
/// </summary>
internal static class InputSwallowPolicy
{
    /// <summary>
    /// 最长封锁时长（毫秒）。原地读档实测 &lt; 20s（含 10s 等写盘上限），但慢预载（装了一堆内容 mod 时
    /// `PreloadManager.LoadRunAssets` 可能几十秒）⇒ 上限放到 60s；它的作用只是"绝不永久锁死"，不是"越短越好"。
    /// </summary>
    public const long MaxSwallowMs = 60_000;

    /// <summary>该事件要不要吞。只有闸门真的挂在树上时才吞（节点被外部移除 ⇒ 不吞，免得黑屏又没输入）。</summary>
    public static bool ShouldSwallow(bool guardActive, bool nodeInTree)
    {
        return guardActive && nodeInTree;
    }

    /// <summary>
    /// 是否已经锁太久、该自动解除了。`startedAtMs` / `nowMs` 用同一个单调时钟（`Time.GetTicksMsec`）。
    /// 时钟回绕（now &lt; started）按"没过期"处理：解除是安全动作，但不能因为回绕提前放开。
    /// </summary>
    public static bool HasTimedOut(long startedAtMs, long nowMs, long maxMs = MaxSwallowMs)
    {
        if (maxMs <= 0)
        {
            return false;
        }

        if (nowMs < startedAtMs)
        {
            return false;
        }

        return nowMs - startedAtMs >= maxMs;
    }
}

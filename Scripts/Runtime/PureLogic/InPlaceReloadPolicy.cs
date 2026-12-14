namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「原地读档」（P3 局内 SL）的前置判据 —— 纯逻辑，可单测。
///
/// 背景：「重开本房」现在走的是「回主菜单 → 再快速读档」（`NPauseMenuRestartRoomPatch` →
/// `LocalQuickRestartLoader`），结果与「原地读档」完全一致，只是多了一趟主菜单往返。
/// 原地版的危险动作是 `RunManager.CleanUp()`（会释放同步器、断开网络、清空弹层与 State），
/// 所以**任何一条前置不成立都必须交回旧链路**，不能半拆局。
///
/// ⚠ 判据只看"能不能安全开拆"；存档是否属于本队、写盘是否完成由调用方在拆局之前另行校验。
/// </summary>
internal static class InPlaceReloadPolicy
{
    /// <summary>环境变量置 0 可强制走旧链路（原地版出问题时的救急开关）。</summary>
    public const string EnvVarName = "LMC_INPLACE_RELOAD";

    /// <summary>环境变量是否把原地读档关掉了（默认开）。</summary>
    public static bool IsDisabledByEnvironment(string? raw)
    {
        return string.Equals(raw, "0", System.StringComparison.Ordinal)
            || string.Equals(raw, "off", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw, "false", System.StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 能不能尝试原地读档。返回 false 时给出**被挡原因**（写进日志锚点，判读时不用猜）。
    /// </summary>
    public static bool ShouldAttempt(
        bool sessionEnabled,
        bool runInProgress,
        bool isNetworkClient,
        bool disabledByEnvironment,
        out string skipReason)
    {
        if (disabledByEnvironment)
        {
            skipReason = "env-disabled";
            return false;
        }

        if (!sessionEnabled)
        {
            skipReason = "session-disabled";
            return false;
        }

        // 还没进局 / 已经结算完：没有可回滚的存档点，也没有可拆的局。
        // （`RunManager.IsInProgress` 本身就是 `State != null`，而 `State` 是私有的。）
        if (!runInProgress)
        {
            skipReason = "run-not-in-progress";
            return false;
        }

        // 客户端席位不持有权威存档（读档是主机的事）。
        if (isNetworkClient)
        {
            skipReason = "network-client";
            return false;
        }

        skipReason = string.Empty;
        return true;
    }
}

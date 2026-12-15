using System.Collections.Generic;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 火堆房间就绪回调（<c>NRestSiteRoom._Ready</c> 之后）要不要刷新选项 / 要不要继续重试（r478，纯逻辑可单测）。
///
/// 背景（待查-19，2026-12-06 r454 登记）：原版 <c>NRestSiteRoom.UpdateRestSiteOptions</c> 会先
/// **QueueFree 掉全部选项按钮**，再按当前席位剩余选项重建。而瓦库托管在 `BeginRestSite` 当场就把
/// 自己的选项答完了（`RestSiteSynchronizer` 把 `options` 清空）——如果房间就绪回调比自动作答晚到，
/// 当前席位已经没有选项，照旧调刷新 = 把列表清空，并且空转重试 7 次
/// （r454 日志：`休息区选项已刷新 ×7` → `休息区进入后选项检查: attempt=6, options=0, localOptions=0`）。
/// 读档进火堆时这条时序竞争同样存在（2026-12-15 待查-19 复核）。
///
/// 规则：**当前席位已经答完（选过选项或选项已清空）⇒ 不刷新、不重试**，直接收尾（补画气泡 + 滚动条）。
/// 席位还没答完、只是选项暂时还没同步到 ⇒ 维持原来的行为（刷新 + 重试到上限）。
/// </summary>
internal static class RestSiteReadyRefreshPolicy
{
    /// <summary>当前席位是否已答完：选过选项，或剩余选项数为 0。</summary>
    internal static bool IsSeatFinished(bool hasChosenOption, int localOptionCount)
    {
        return hasChosenOption || localOptionCount <= 0;
    }

    /// <summary>
    /// 要不要调 <c>RestSiteUiRefreshUtil.TryRefresh</c> 重建选项按钮。
    /// 只在该席还有可选项时才刷新（否则重建结果是空列表）。
    /// </summary>
    internal static bool ShouldRefresh(bool seatFinished, int localOptionCount)
    {
        return !seatFinished && localOptionCount > 0;
    }

    /// <summary>
    /// 这一轮选项检查没看到选项时，要不要下一帧再试。
    /// 已答完的席位不再空转重试；未答完且两侧计数都是 0 才等同步/刷新。
    /// </summary>
    internal static bool ShouldRetry(bool seatFinished, int roomOptionCount, int localOptionCount, int attempt, int maxAttempts)
    {
        if (seatFinished)
        {
            return false;
        }

        return roomOptionCount <= 0 && localOptionCount <= 0 && attempt < maxAttempts;
    }

    /// <summary>已答完的席位列表文本（诊断日志用，空列表返回 "[]"）。</summary>
    internal static string DescribeFinishedSeats(IReadOnlyList<ulong> finishedSeatIds)
    {
        return finishedSeatIds.Count == 0 ? "[]" : "[" + string.Join(",", finishedSeatIds) + "]";
    }
}

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LocalMultiControl.Scripts.Models.Relics;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「至今犹存的四权之神」**方案 3 · 血量召唤**的战斗界面按钮运行时（2026-12-12）。
///
/// 需求原文（TODO §待可行性分析 第 3 条）：**战斗内消耗血量召唤分身**，分身瓦库托管；
/// 战斗结束分身还剩多少血就还多少血（返还已由 r458 的「战后回馈 = 存活分身剩余血 × 25%」覆盖）。
///
/// 用户 2026-12-12 拍板的三条口径：
/// <list type="bullet">
/// <item>入口 = **战斗内按钮**（复用切人按钮容器，条件显示；与「我们联合」「强行结束回合」同一挂点）；</item>
/// <item>成本 = **当前血的 50%**（向下取整，至少留 1 点）；</item>
/// <item>次数 = **每场一次**，与死亡触发共用"本场已召唤"标记，**不消耗**遗物计数。</item>
/// </list>
/// 真正的生成与扣血都在 <see cref="FourElementsCloneFactory.SummonActivelyAsync"/>；
/// 本文件只负责"找到该由哪个本体发动 + 按钮显隐 + 点击入口"。
/// </summary>
internal static class LocalWakuuFourElementsSummon
{
    /// <summary>流程进行中（防重入：召唤是异步的，按钮可能被连点）。</summary>
    private static bool _flowInFlight;

    /// <summary>
    /// 按钮可见性的探针节流：<c>LocalCombatSwitchButtons.Refresh</c> 每 100ms 调一次，
    /// 这里再做 250ms 缓存（判定要枚举席位 / 读遗物，没必要每次都做）。
    /// </summary>
    private const long ButtonProbeIntervalMs = 250L;

    private static long _lastButtonProbeMs;
    private static bool _lastButtonProbeResult;

    /// <summary>战斗界面按钮是否显示（由 <c>LocalCombatSwitchButtons.Refresh</c> 驱动）。</summary>
    internal static bool ShouldShowButton()
    {
        long now = Environment.TickCount64;
        if (_lastButtonProbeMs != 0L && now - _lastButtonProbeMs < ButtonProbeIntervalMs)
        {
            return _lastButtonProbeResult;
        }

        _lastButtonProbeMs = now;
        _lastButtonProbeResult = ProbeShouldShowButton();
        return _lastButtonProbeResult;
    }

    private static bool ProbeShouldShowButton()
    {
        if (!LocalSelfCoopContext.IsEnabled
            || !LocalWakuuAutopilotConfig.FourElements
            || _flowInFlight
            || !(CombatManager.Instance?.IsInProgress ?? false))
        {
            return false;
        }

        try
        {
            CombatState? state = CombatManager.Instance?.DebugOnlyGetState();
            // 只在玩家回合显示：主动改玩家表 / 加生物要避开敌方动作栈。
            if (state == null || state.CurrentSide != CombatSide.Player)
            {
                return false;
            }

            Player? owner = TryResolveOwner(state);
            return owner != null && FourElementsCloneFactory.ShouldShowActiveSummonButton(owner, state);
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"[四权之神] 血量召唤按钮探测失败（本次不显示）: {exception.Message}");
            return false;
        }
    }

    /// <summary>按钮被点（Godot 信号回调，同步入口）：先做一遍与显隐同源的校验，再启动异步召唤。</summary>
    internal static void OnButtonPressed()
    {
        if (_flowInFlight)
        {
            LocalMultiControlLogger.Info("[四权之神] 血量召唤忽略本次点击：上一次召唤还在进行中。");
            return;
        }

        if (!LocalWakuuAutopilotConfig.FourElements)
        {
            LocalMultiControlLogger.Info("[四权之神] 血量召唤无法发动：设置页「至今犹存的四权之神」未开启。");
            return;
        }

        if (!(CombatManager.Instance?.IsInProgress ?? false))
        {
            LocalMultiControlLogger.Info("[四权之神] 血量召唤无法发动：不在战斗中。");
            return;
        }

        CombatState? state = CombatManager.Instance?.DebugOnlyGetState();
        if (state == null || state.CurrentSide != CombatSide.Player)
        {
            LocalMultiControlLogger.Info("[四权之神] 血量召唤无法发动：当前不是玩家回合。");
            return;
        }

        Player? owner = TryResolveOwner(state);
        if (owner == null)
        {
            LocalMultiControlLogger.Warn("[四权之神] 血量召唤无法发动：找不到持有遗物的真人席位。");
            return;
        }

        if (!FourElementsCloneFactory.ShouldShowActiveSummonButton(owner, state))
        {
            LocalMultiControlLogger.Info(
                $"[四权之神] 血量召唤无法发动：条件不满足（本场已召唤 / 血量太低 / 栏位已满）: owner={owner.NetId}, "
                + $"hp={owner.Creature?.CurrentHp}/{owner.Creature?.MaxHp}");
            return;
        }

        _flowInFlight = true;
        // 显式丢弃：召唤里有多个 await，异常由 TaskHelper 兜住并打日志，绝不打穿游戏信号链。
        _ = TaskHelper.RunSafely(RunAsync(owner));
    }

    private static async Task RunAsync(Player owner)
    {
        try
        {
            await FourElementsCloneFactory.SummonActivelyAsync(owner, "[四权之神/血量召唤]");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"[四权之神] 血量召唤流程异常（已忽略，不影响战斗）: owner={owner.NetId}, error={exception}");
        }
        finally
        {
            _flowInFlight = false;
            InvalidateButtonProbe();
        }
    }

    /// <summary>退局复位（<c>LocalMultiControlRuntime.OnRunCleanup</c>）：只清防重入与探针缓存。</summary>
    internal static void ResetForRun(string source)
    {
        _flowInFlight = false;
        InvalidateButtonProbe();
        LocalMultiControlLogger.Info($"[四权之神] 血量召唤按钮已复位（source={source}）");
    }

    private static void InvalidateButtonProbe()
    {
        _lastButtonProbeMs = 0L;
    }

    /// <summary>
    /// 该由哪个本体发动 = **持遗物的真人席位**，优先当前前台、其次主席位、最后按本地席位顺序兜底。
    ///
    /// 两个真人席位各持一件【四权之神】时，前台那个先发动（与"当前是谁在操作"一致）；
    /// 前台不是真人（切到瓦库）时退到其它真人席位。
    /// </summary>
    private static Player? TryResolveOwner(CombatState state)
    {
        try
        {
            RunState? runState = RunManager.Instance.DebugOnlyGetState();
            if (runState?.Players == null)
            {
                return null;
            }

            SeatRegistry seats = LocalSeatSource.CurrentSeats();
            List<ulong> ordered = new();
            if (seats.ForegroundSeatId != 0UL)
            {
                ordered.Add(seats.ForegroundSeatId);
            }

            if (seats.PrimarySeatId != 0UL)
            {
                ordered.Add(seats.PrimarySeatId);
            }

            ordered.AddRange(seats.LocalSeatIds);

            foreach (ulong seatId in ordered)
            {
                if (seats.DriverOf(seatId) != SeatDriverMode.Human)
                {
                    continue;
                }

                Player? candidate = state.GetPlayer(seatId);
                if (candidate?.Creature == null || !candidate.Creature.IsAlive)
                {
                    continue;
                }

                if (candidate.Relics.Any((relic) => relic is LocalWakuuFourElementsRelic))
                {
                    return candidate;
                }
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"[四权之神] 血量召唤解析本体失败: {exception.Message}");
        }

        return null;
    }
}

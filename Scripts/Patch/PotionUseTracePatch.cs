using System;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// TODO §待办-1（2026-12-01 登记）：药水「喝了没反应 / 卡在半路」缺一条轨迹锚点。
///
/// 现状只有 <see cref="UsePotionActionWatchdogPatch"/>（动作层超时看门狗）：它能证明"卡住了"，
/// 但分不清**没进 <c>PotionModel.OnUseWrapper</c> / 进了但效果里 await 卡住 / 正常收尾**；
/// 而且我们自己的托管喝药（<c>LocalWakuuPotionAutoUse</c>）直调 <c>OnUseWrapper</c>、不经
/// <c>UsePotionAction</c>，那一层看门狗完全看不到。
///
/// 本补丁**只加日志、不改行为**：
/// <list type="bullet">
///   <item>前缀打「使用开始」（药水 / 归属 / 目标 / 前台 / 上下文 / 回合），同步段抛异常时也会留痕；</item>
///   <item>后缀把返回的 <see cref="Task"/> 包一层，记「使用完成」（含耗时）或「使用异常」（类型 + 栈顶 4 帧）；</item>
///   <item>超过 <see cref="StallWarnMs"/> 仍未完成时补一条「仍在等待」（一次性），把"有开始无完成"钉成
///         确定结论后再继续等最终结果。</item>
/// </list>
/// 判据：三条全缺 = 根本没走到 <c>OnUseWrapper</c>（拦截 / 目标判定在上游）；
/// 有开始 + 仍在等待 = 效果里 await 卡住（看「异常」那条的栈顶定位是谁）。
/// 药水是低频操作，可以全量打，不涉及热路径。
/// </summary>
[HarmonyPatch(typeof(PotionModel), "OnUseWrapper")]
internal static class PotionUseTracePatch
{
    /// <summary>超过这个时长还没完成就补一条「仍在等待」（与动作层看门狗 2000ms 的量级对齐、略放宽）。</summary>
    private const int StallWarnMs = 3000;

    /// <summary>异常锚点里保留几帧栈（够看出是我们 / 原版 / 第三方）。</summary>
    private const int ExceptionFrameCount = 4;

    [HarmonyPrefix]
    private static void Prefix(PotionModel __instance, Creature? target, out TraceState? __state)
    {
        __state = null;
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
        {
            return;
        }

        try
        {
            __state = TraceState.Capture(__instance, target);
            LocalMultiControlLogger.Info($"[药水轨迹] 使用开始 {__state.Describe()}");
        }
        catch (Exception exception)
        {
            // 探针自身绝不能影响用药：描述失败就退化成不带上下文的锚点。
            __state = TraceState.CaptureMinimal(__instance);
            LocalMultiControlLogger.Warn(
                $"[药水轨迹] 使用开始（上下文描述失败，已退化） {__state.Describe()} 描述异常={DescribeException(exception)}");
        }
    }

    [HarmonyPostfix]
    private static void Postfix(Task __result, TraceState? __state)
    {
        if (__state == null || __result == null)
        {
            return;
        }

        _ = TraceAsync(__result, __state);
    }

    private static async Task TraceAsync(Task potionTask, TraceState state)
    {
        try
        {
            using (CancellationTokenSource stallCts = new CancellationTokenSource())
            {
                Task stallTimer = Task.Delay(StallWarnMs, stallCts.Token);
                Task finished = await Task.WhenAny(potionTask, stallTimer).ConfigureAwait(false);
                stallCts.Cancel();  // 药水先结束时把计时器收掉，别留一个 3s 的僵尸 Task
                if (!ReferenceEquals(finished, potionTask))
                {
                    LocalMultiControlLogger.Warn(
                        $"[药水轨迹] 仍在等待（>{StallWarnMs}ms 未完成，疑似效果里 await 卡住；继续等最终结果） {state.Describe()}");
                }
            }

            // 无论有没有先超时，都等真正结束再落结论（异常在这里照原样进 catch）。

            await potionTask.ConfigureAwait(false);
            LocalMultiControlLogger.Info($"[药水轨迹] 使用完成 {state.Describe(Environment.TickCount64)}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"[药水轨迹] 使用异常 {state.Describe(Environment.TickCount64)} {DescribeException(exception)}");
        }
    }

    private static string DescribeException(Exception exception)
    {
        if (exception == null)
        {
            return "unknown";
        }

        string text = $"类型={exception.GetType().Name} 消息={exception.Message}";
        string? stack = exception.StackTrace;
        if (!string.IsNullOrWhiteSpace(stack))
        {
            string[] frames = stack!.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n');
            int taken = 0;
            foreach (string frame in frames)
            {
                string trimmed = frame.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                text += $" | {trimmed}";
                if (++taken >= ExceptionFrameCount)
                {
                    break;
                }
            }
        }

        return text;
    }

    /// <summary>用药那一刻的现场快照（前缀抓、后缀/异步续体用，避免 await 之后现场已经变了）。</summary>
    private sealed class TraceState
    {
        private TraceState(long startMs, string potion, string owner, string target, string seat)
        {
            StartMs = startMs;
            Potion = potion;
            Owner = owner;
            Target = target;
            Seat = seat;
        }

        private long StartMs { get; }

        private string Potion { get; }

        private string Owner { get; }

        private string Target { get; }

        private string Seat { get; }

        internal static TraceState Capture(PotionModel potion, Creature? target)
        {
            string potionId = SafePotionId(potion);
            Player? owner = null;
            try
            {
                owner = potion.Owner;
            }
            catch
            {
                // 规范化实例上 Owner 会抛 CanonicalModelException；探针不该因此丢锚点。
            }

            string ownerText = owner == null
                ? "null"
                : $"{owner.NetId}({owner.Character.Id.Entry})";
            int round = 0;
            try
            {
                round = owner?.Creature?.CombatState?.RoundNumber ?? 0;
            }
            catch
            {
            }

            string targetText = target == null ? "无" : $"{target.LogName}(netId={DescribeNetId(target)})";
            string seatText = $"前台={LocalSeatSource.ForegroundSeatId()} 上下文={FormatSeat(LocalSeatSource.ContextSeatId())}";

            return new TraceState(
                Environment.TickCount64,
                potionId,
                ownerText,
                targetText,
                $"{seatText} 回合={round}");
        }

        /// <summary>退化版：只留药水 id（描述上下文时抛异常的兜底）。</summary>
        internal static TraceState CaptureMinimal(PotionModel potion)
        {
            return new TraceState(Environment.TickCount64, SafePotionId(potion), "?", "?", "?");
        }

        internal string Describe(long? endMs = null)
        {
            string elapsed = endMs.HasValue
                ? $" 用时={endMs.Value - StartMs}ms"
                : string.Empty;
            return $"potion={Potion} owner={Owner} target={Target} {Seat}{elapsed}";
        }

        private static string SafePotionId(PotionModel potion)
        {
            try
            {
                return potion.Id.Entry;
            }
            catch
            {
                return "?";
            }
        }

        private static string DescribeNetId(Creature creature)
        {
            try
            {
                // Creature 自己没有 NetId：玩家生物走 Player.NetId，怪物没有席位（取 Monster.Title 太吵，记 0）。
                return creature.Player?.NetId.ToString() ?? "0";
            }
            catch
            {
                return "?";
            }
        }

        private static string FormatSeat(ulong? seat)
        {
            return seat?.ToString() ?? "null";
        }
    }
}

using System;
using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Saves.Managers;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 「Progress parse」校验噪音过滤（r410，2026-11-28；TODO.md §待做（日志卫生））。
///
/// <para>在 <c>Log.Warn</c> 前缀压掉 <c>ProgressSaveManager.LoadProgress</c> 逐条打的
/// 「未知 mod 内容」校验 WARN（0.114 起实机一局 7009 条），并在每次读档结束时补一条汇总
/// <c>[进度校验噪音已过滤]</c> 留痕。判据与汇总格式在纯逻辑
/// <see cref="ProgressParseNoisePolicy"/> / <see cref="ProgressParseNoiseAccumulator"/>（有单测）。</para>
///
/// <para><b>为什么不是清存档</b>：用户 2026-11-25 口径 —— 那些"未启用 mod 的残留条目"不能清
/// （以后还要玩那些 mod，清了战绩/图鉴就没了）⇒ 只能让游戏不报这些错（关掉开关即恢复原版逐条 WARN）。</para>
///
/// <para><b>安全边界</b>：<c>IsFatal = True</c> 与其它校验错误一律原样放行（真正的存档损坏必须看见）；
/// 前缀自身出任何异常都返回 true（= 不拦），绝不能用一条日志补丁吞掉游戏信息。</para>
/// </summary>
[HarmonyPatch]
internal static class ProgressParseNoiseFilterPatch
{
    private static readonly ProgressParseNoiseAccumulator Accumulator = new();

    /// <summary>
    /// 压掉一条「未知模型」校验 WARN。命中时计入汇总，返回 false（不交给原方法）。
    ///
    /// <para>⚠ 为什么要同时挂 <see cref="Logger.LogMessage(LogLevel, LogType, string, int)"/>：
    /// <c>Log.Warn</c> 的方法体只有一句转发，**可能被 JIT 内联**进调用方
    /// （本项目已有先例：`GetPlayerNameRaw` 的调用点被内联、补丁拦不住 ⇒ r375 改在名牌节点上重写）。
    /// 这里两层都拦：常规路径命中 <c>Log.Warn</c>；万一被内联，最终一定走
    /// <c>Logger.LogMessage</c>（方法体大、几乎不会被内联）⇒ 仍能压住。</para>
    /// </summary>
    [HarmonyPatch(typeof(Log), nameof(Log.Warn), new[] { typeof(string), typeof(int) })]
    [HarmonyPrefix]
    private static bool WarnPrefix(string text)
    {
        try
        {
            if (!LocalWakuuAutopilotConfig.ProgressParseNoiseFilter)
            {
                return true;
            }

            if (!ProgressParseNoisePolicy.ShouldFilter(text))
            {
                return true;
            }

            Accumulator.Record(text);
            return false;
        }
        catch
        {
            // 日志补丁绝不能因为自己的解析问题吞掉游戏信息。
            return true;
        }
    }

    /// <summary>
    /// 最终兜底：<see cref="Logger.LogMessage(LogLevel, LogType, string, int)"/> 是所有日志的唯一汇聚点。
    /// 只在 WARN 级别 + 同一套判据命中时压掉（重复命中不会重复计数：<c>Log.Warn</c> 那层已返回 false）。
    /// </summary>
    [HarmonyPatch(typeof(Logger), nameof(Logger.LogMessage), new[]
    {
        typeof(LogLevel),
        typeof(LogType),
        typeof(string),
        typeof(int),
    })]
    [HarmonyPrefix]
    private static bool LoggerLogMessagePrefix(LogLevel level, string text)
    {
        try
        {
            if (level != LogLevel.Warn || !LocalWakuuAutopilotConfig.ProgressParseNoiseFilter)
            {
                return true;
            }

            if (!ProgressParseNoisePolicy.ShouldFilter(text))
            {
                return true;
            }

            Accumulator.Record(text);
            return false;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>每次读档开始记一轮（丢掉上一轮的计数）。</summary>
    [HarmonyPatch(typeof(ProgressSaveManager), nameof(ProgressSaveManager.LoadProgress))]
    [HarmonyPrefix]
    private static void LoadProgressPrefix()
    {
        try
        {
            Accumulator.Begin();
        }
        catch
        {
            // 忽略：统计失败不影响读档本身。
        }
    }

    /// <summary>读档结束补一条汇总（本轮没压掉任何东西就不打，避免刷屏）。</summary>
    [HarmonyPatch(typeof(ProgressSaveManager), nameof(ProgressSaveManager.LoadProgress))]
    [HarmonyPostfix]
    private static void LoadProgressPostfix()
    {
        try
        {
            string? summary = Accumulator.BuildSummary();
            if (summary != null)
            {
                LocalMultiControlLogger.Info(summary);
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"{ProgressParseNoisePolicy.SummaryPrefix} 汇总输出失败（忽略）: {exception.Message}");
        }
    }
}

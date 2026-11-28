using System;
using System.Collections.Generic;
using System.Linq;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「Progress parse」校验噪音过滤的纯逻辑（r410，2026-11-28）。
///
/// <para><b>病灶</b>：游戏 0.114 起 <c>ProgressSaveManager.LoadProgress</c> 会把存档里**认不出的 ModelId**
/// 逐条打 <c>[WARN] Progress parse: ValidationError { Severity = Warning, Path = DiscoveredCards,
/// Message = Unknown CardModel ID: …, IsFatal = False }</c>。这些条目来自"已装但当前未启用"的 mod，
/// 实测一局 7009 条（占该局日志 36%）。用户口径（2026-11-25）：**不清存档**（这些 mod 以后还要玩，
/// 清了战绩/图鉴就没了）⇒ 从日志侧过滤。</para>
///
/// <para><b>边界</b>（错方向的代价不对称，所以判据写得死窄）：只压
/// 「以 <c>Progress parse:</c> 开头 + 含 <c>ValidationError</c> + 含 <c>IsFatal = False</c> + 含
/// <c>Unknown … ID:</c>」这一类；<c>IsFatal = True</c> 与其它校验错误（真正的存档损坏）**原样放行**。</para>
///
/// <para><b>留痕</b>：过滤只压逐条 WARN，每次读档结束补一条汇总
/// <c>[进度校验噪音已过滤] 共 N 条 / 段=… 例=…</c>，想彻底看原始明细就把开关关掉重开一次。</para>
/// </summary>
internal static class ProgressParseNoisePolicy
{
    /// <summary>游戏侧日志前缀（<c>ProgressSaveManager.LoadProgress</c> 循环里逐条打的那句）。</summary>
    internal const string LogPrefix = "Progress parse:";

    /// <summary>汇总行前缀（判读锚点）。</summary>
    internal const string SummaryPrefix = "[进度校验噪音已过滤]";

    /// <summary>段名解析失败时的兜底（例如格式化变了）。</summary>
    internal const string UnknownSection = "未知段";

    /// <summary>
    /// 这条日志是不是「未知模型」这一类可压的校验噪音。
    /// <c>IsFatal = True</c> 永远返回 false（必须放行，那是真的存档损坏）。
    /// </summary>
    internal static bool ShouldFilter(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (!text.StartsWith(LogPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        if (!text.Contains("ValidationError", StringComparison.Ordinal))
        {
            return false;
        }

        // 只压非致命项。注意 ToString 的形态是 `…, IsFatal = False }`。
        if (!text.Contains("IsFatal = False", StringComparison.Ordinal))
        {
            return false;
        }

        // 「未知模型」这一类（Unknown CardModel ID / Unknown RelicModel ID / …）。
        return text.Contains("Unknown ", StringComparison.Ordinal)
            && text.Contains(" ID:", StringComparison.Ordinal);
    }

    /// <summary>
    /// 从日志文本里取段名（<c>Path = DiscoveredCards</c> → <c>DiscoveredCards</c>）。
    /// 取不到时返回 <see cref="UnknownSection"/>（宁可汇总里难看，也不要丢计数）。
    /// </summary>
    internal static string ClassifySection(string text)
    {
        string? path = ExtractFieldValue(text, "Path");
        if (string.IsNullOrWhiteSpace(path))
        {
            return UnknownSection;
        }

        // 段名可能带索引（如 `CardStats.[545]`）⇒ 只留第一段标识。
        int bracket = path.IndexOf('[');
        if (bracket > 0)
        {
            path = path.Substring(0, bracket);
        }

        return path.Trim().TrimEnd('.');
    }

    /// <summary>
    /// 从日志文本里取「示例 id」（<c>Message = Unknown CardModel ID: XXX</c> → <c>XXX</c>）。
    /// 取不到时返回空串。
    /// </summary>
    internal static string ClassifyExample(string text)
    {
        string? message = ExtractFieldValue(text, "Message");
        if (string.IsNullOrWhiteSpace(message))
        {
            return string.Empty;
        }

        int index = message.IndexOf(" ID:", StringComparison.Ordinal);
        if (index >= 0)
        {
            string tail = message.Substring(index + 4).TrimStart(' ', ':', '\t');
            int comma = tail.IndexOf(',');
            if (comma >= 0)
            {
                tail = tail.Substring(0, comma);
            }

            return tail.Trim();
        }

        return string.Empty;
    }

    /// <summary>
    /// 取 `字段 = 值,` 形式里的值（record 的 ToString 形态）。取不到返回 null。
    /// </summary>
    private static string? ExtractFieldValue(string text, string fieldName)
    {
        string token = fieldName + " = ";
        int start = text.IndexOf(token, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += token.Length;
        int end = text.IndexOf(',', start);
        if (end < 0)
        {
            end = text.IndexOf('}', start);
        }

        if (end < 0)
        {
            end = text.Length;
        }

        return text.Substring(start, end - start).Trim();
    }
}

/// <summary>
/// 「Progress parse」噪音的累计器：逐条记账（段计数 + 前几个示例），读档结束时出一条汇总。
/// 计数器本身是纯逻辑（无游戏类型依赖），可单测；线程安全（读档可能不在主线程）。
/// </summary>
internal sealed class ProgressParseNoiseAccumulator
{
    private readonly object _lock = new();
    private readonly Dictionary<string, int> _bySection = new(StringComparer.Ordinal);
    private readonly List<string> _examples = new();
    private int _total;

    /// <summary>单次读档最多留几个示例 id（汇总行别太长）。</summary>
    internal const int MaxExamples = 3;

    /// <summary>开始一次新的读档统计（丢掉上一轮）。</summary>
    internal void Begin()
    {
        lock (_lock)
        {
            _bySection.Clear();
            _examples.Clear();
            _total = 0;
        }
    }

    /// <summary>记一条被压掉的噪音。</summary>
    internal void Record(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        string section = ProgressParseNoisePolicy.ClassifySection(text);
        string example = ProgressParseNoisePolicy.ClassifyExample(text);

        lock (_lock)
        {
            _total++;
            _bySection.TryGetValue(section, out int count);
            _bySection[section] = count + 1;

            if (_examples.Count < MaxExamples
                && !string.IsNullOrEmpty(example)
                && !_examples.Contains(example, StringComparer.Ordinal))
            {
                _examples.Add(example);
            }
        }
    }

    /// <summary>
    /// 生成汇总行；本轮一条都没压掉时返回 null（不刷屏）。
    /// 段按条数降序：<c>共 N 条 / 段=DiscoveredCards(3717)、DiscoveredRelics(1449) 例=a、b、c</c>。
    /// </summary>
    internal string? BuildSummary()
    {
        lock (_lock)
        {
            if (_total == 0)
            {
                return null;
            }

            string sections = string.Join(
                "、",
                _bySection
                    .OrderByDescending((pair) => pair.Value)
                    .ThenBy((pair) => pair.Key, StringComparer.Ordinal)
                    .Select((pair) => $"{pair.Key}({pair.Value})"));

            string examples = _examples.Count == 0 ? "（无）" : string.Join("、", _examples);

            return $"{ProgressParseNoisePolicy.SummaryPrefix} 共 {_total} 条 / 段={sections} 例={examples}"
                + "（只压「未知 mod 内容」这一类；开关 progressParseNoiseFilter 关闭可看原始明细）";
        }
    }
}

#nullable enable
using System;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 卡面文本的**纯逻辑**判定（2026-12-05，待查-18）。
///
/// <para>只认**原始本地化文本**（<c>LocString.GetRawText()</c>）。不要传
/// <c>GetFormattedText()</c> 的结果：SmartFormat 在读取时机拿不到 <c>diff()</c> /
/// <c>energyIcons()</c> 这些扩展，游戏会打 ERROR 级 <c>Localization formatting error!</c>
/// 再返回原文（r435~r436 每局 7~35 条），而我们只需要关键词命中。</para>
/// </summary>
internal static class WakuuCardTextPolicy
{
    /// <summary>斩杀收益的关键词（中文口径；第三方卡只要本地化文本用同一个词也能命中）。</summary>
    internal const string KillBonusKeyword = "斩杀";

    /// <summary>原始卡面文本里是否带「斩杀」（认不出机制时的宽一档兜底）。</summary>
    internal static bool ContainsKillBonus(string? rawText)
    {
        return !string.IsNullOrEmpty(rawText)
            && rawText.Contains(KillBonusKeyword, StringComparison.Ordinal);
    }
}

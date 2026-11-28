using System.Linq;
using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 「Progress parse」校验噪音过滤的纯逻辑测试（r410，2026-11-28）。
///
/// 样本取自实机日志（`logs-archive/godot__20261128-112756__r409.log`：一局 7009 条，
/// 全部是「未知 mod 内容 + 非致命」）。
/// </summary>
[TestFixture]
public class ProgressParseNoisePolicyTests
{
    private const string UnknownCard =
        "Progress parse: ValidationError { Severity = Warning, Path = DiscoveredCards, "
        + "Message = Unknown CardModel ID: CARD.GENSOKYOSPIRE-SEARING_VENGEFUL_SPIRIT, IsFatal = False }";

    private const string DuplicateStats =
        "Progress parse: ValidationError { Severity = Warning, Path = CardStats.[545], "
        + "Message = Duplicate card stats for CARD.YUWANCARD-PIG_ROAR, merging, IsFatal = False }";

    private const string FatalUnknownModel =
        "Progress parse: ValidationError { Severity = Fatal, Path = DiscoveredCards, "
        + "Message = Unknown CardModel ID: CARD.X, IsFatal = True }";

    [Test]
    public void 只压未知模型且非致命这一类()
    {
        Assert.That(ProgressParseNoisePolicy.ShouldFilter(UnknownCard), Is.True);

        Assert.That(
            ProgressParseNoisePolicy.ShouldFilter(DuplicateStats),
            Is.False,
            "重复统计（Duplicate…）不是「未启用 mod 的残留」，要原样放行");

        Assert.That(
            ProgressParseNoisePolicy.ShouldFilter(FatalUnknownModel),
            Is.False,
            "IsFatal = True 是真正的存档损坏，绝不能被吞");

        Assert.That(
            ProgressParseNoisePolicy.ShouldFilter("其它模块的日志"),
            Is.False,
            "非 Progress parse 的日志一律不动");

        Assert.That(ProgressParseNoisePolicy.ShouldFilter(null), Is.False);
        Assert.That(ProgressParseNoisePolicy.ShouldFilter(string.Empty), Is.False);
    }

    [Test]
    public void 段名与示例id解析()
    {
        Assert.That(ProgressParseNoisePolicy.ClassifySection(UnknownCard), Is.EqualTo("DiscoveredCards"));
        Assert.That(
            ProgressParseNoisePolicy.ClassifySection(DuplicateStats),
            Is.EqualTo("CardStats"),
            "带索引的段名要截掉 [545] 与尾点");

        Assert.That(
            ProgressParseNoisePolicy.ClassifyExample(UnknownCard),
            Is.EqualTo("CARD.GENSOKYOSPIRE-SEARING_VENGEFUL_SPIRIT"));

        Assert.That(
            ProgressParseNoisePolicy.ClassifySection("随便一行没有字段"),
            Is.EqualTo(ProgressParseNoisePolicy.UnknownSection));
        Assert.That(ProgressParseNoisePolicy.ClassifyExample("随便一行没有字段"), Is.Empty);
    }

    [Test]
    public void 汇总按段降序并保留前三个示例()
    {
        ProgressParseNoiseAccumulator accumulator = new();
        accumulator.Begin();

        accumulator.Record(UnknownCard);
        accumulator.Record(
            "Progress parse: ValidationError { Severity = Warning, Path = DiscoveredCards, "
            + "Message = Unknown CardModel ID: CARD.B, IsFatal = False }");
        accumulator.Record(
            "Progress parse: ValidationError { Severity = Warning, Path = DiscoveredRelics, "
            + "Message = Unknown RelicModel ID: RELIC.C, IsFatal = False }");
        accumulator.Record(
            "Progress parse: ValidationError { Severity = Warning, Path = DiscoveredCards, "
            + "Message = Unknown CardModel ID: CARD.D, IsFatal = False }");

        string? summary = accumulator.BuildSummary();
        Assert.That(summary, Is.Not.Null);
        Assert.That(summary!, Does.StartWith(ProgressParseNoisePolicy.SummaryPrefix));
        Assert.That(summary, Does.Contain("共 4 条"));
        Assert.That(summary, Does.Contain("DiscoveredCards(3)、DiscoveredRelics(1)"), "段按条数降序");
        Assert.That(summary, Does.Contain("CARD.GENSOKYOSPIRE-SEARING_VENGEFUL_SPIRIT"));
        Assert.That(summary, Does.Contain("RELIC.C"));
        Assert.That(summary, Does.Contain("CARD.B"));
        Assert.That(
            summary,
            Does.Not.Contain("CARD.D"),
            "示例只留前三个（第 4 条 CARD.D 应被截掉）");

        accumulator.Begin();
        Assert.That(accumulator.BuildSummary(), Is.Null, "新一轮没压掉任何东西 ⇒ 不打汇总");
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 选牌场景（可行性分析 §9.1）：由 CardSelectCmd 的专用入口 / 来源模型直接判定。
/// 仅在「智能选牌优先级」开关开启时生效；未知场景一律维持既有 cardPickMode 策略。
/// </summary>
internal enum WakuuPickScenario
{
    /// <summary>未识别 / 无明确优先级语义（走既有策略）。</summary>
    Unknown,

    /// <summary>删除类（永久去掉坏牌）：优先删 诅咒→状态→打击→基础防御→其余→**任务牌最后**。</summary>
    Remove,

    /// <summary>
    /// 消耗类（战斗中消耗手牌）：优先消耗 诅咒→状态→任务→打击→基础防御→其余（**与删除不同**）。
    ///
    /// 为什么与 <see cref="Remove"/> 分开（r365，用户 2026-11-17 口径）：
    /// 「战斗中消耗任务牌不影响战斗外任务牌使用」⇒ 消耗没有删除那种不可逆代价，
    /// 任务牌保持原来的排位（第三档，高于打击/防御），不要跟着"任务牌排最后"的删除口径走。
    /// </summary>
    Exhaust,

    /// <summary>复制类（复制好牌）：首选非坏牌，候选全坏时倒序 防御→打击→任务→状态→诅咒。</summary>
    Copy,

    /// <summary>变化类（变掉平庸牌、保留特殊牌）：优先 打击→防御→其余，硬排除诅咒/状态/任务。</summary>
    Transform,

    /// <summary>
    /// 弃牌类（滤牌/腾手牌，如杂技/预谋/赌徒芯片/行商之手）：优先丢奇巧牌
    /// （Sly，丢弃后自动打出=白嫖一次出牌），其次按坏牌优先的消耗类顺序。
    /// </summary>
    Discard,
}

/// <summary>卡牌按优先级表分类的类别（纯数据，不依赖游戏类型）。</summary>
internal enum WakuuCardKind
{
    Other,
    BasicDefend,
    BasicStrike,
    Quest,
    Status,
    Curse,

    /// <summary>奇巧（Sly）牌：带奇巧标签或被效果临时赋予奇巧，丢弃后本回合自动打出。</summary>
    Sly,

    /// <summary>
    /// **会自己消失的诅咒**（r400，用户 2026-11-24 口径）：【愧疚】（`GUILTY`）在牌组里待满
    /// 5 场战斗后自己从牌组移除 ⇒ 删除场景里把它排到 打击/防御 之后（但仍在「其余」之前），
    /// 免得瓦库把一次删除机会烧在它身上。其它场景与普通诅咒完全同档。
    /// </summary>
    SelfRemovingCurse,
}

/// <summary>
/// 智能选牌优先级纯函数（可行性分析 §9.2 规则表）。不依赖任何游戏类型，可直接单测。
///
/// 规则表（§9.2）：
///   Remove（删除）：Curse &gt; Status &gt; Strike &gt; 基础防御 &gt; **SelfRemovingCurse【愧疚】（r400）** &gt;
///        **过渡牌（一层抓取率高、二/三层低，按落差降序；2026-11-18）** &gt; 其余 &gt; **Quest（最后，r353）**
///        —— **已附魔的打击/防御各降一档**（打 5→4、防 4→3），同档内再**优先删未附魔**的那张
///        （2026-11-28 两轮，见 <c>enchantedFlags</c> / <see cref="RankPriorityOf"/>）
///   【愧疚】自己会在 5 场战斗后离场 ⇒ 删它等于白烧一次删除，排到 打击/防御 之后（仍在「其余」之前：
///   宁可删它也不删一张能用的牌）。其它场景它与普通诅咒同档。
///   Exhaust（消耗）：Curse &gt; Status &gt; Quest &gt; Strike &gt; 基础防御 &gt; 其余（r365 与删除拆开）
///   其余场景见各分支注释。
///   Copy（复制）：首选非 {Curse/Status/Quest/Strike/基础防御} 的牌；候选全为坏牌时
///        倒序 防御 &gt; 打击 &gt; 任务 &gt; 状态 &gt; 诅咒
///   Transform（变化）：Strike &gt; Defend &gt; **过渡牌（按落差降序；2026-11-20）** &gt; 其余从左到右；
///        硬排除 Curse/Status/Quest/Sly
///   Transform + **固定目标**（2026-11-23，<c>WakuuTransformTargetPolicy</c> 判定）：
///        Curse &gt; Status &gt; Strike &gt; Defend &gt; 其余；Quest/Sly 仍硬排除
///        —— 结果与变掉哪张无关 ⇒ 这时该"把最烂的牌换掉"
///   Discard（弃牌，用户追加）：Sly(奇巧) &gt; Curse &gt; Status &gt; Quest &gt; Strike &gt; 基础防御 &gt; 其余
///        —— 奇巧牌丢弃后本回合自动打出，优先丢它是白嫖一次出牌。
/// 跨场景对 Sly 的默认语义：Remove 视同 Other（不优先消耗正面牌）；Copy 视同 Other（可优先复制）；
/// Transform 硬排除（变掉会失去奇巧白嫖机制）。
///
/// ⚠ **"基础打击 / 基础防御"= id 带 STRIKE/DEFEND **且** 稀有度 = `CardRarity.Basic`**（2026-11-28）：
/// 原版各角色的 Strike/Defend 都是 Basic，而 `POMMEL_STRIKE`（剑柄打击）/ `SETUP_STRIKE` 这些
/// 正常牌虽然名字带 STRIKE 却是 Common ⇒ 归「其余」，不许抢在防御前面被删
/// （实机：用户报"不删防御、把过渡牌删了"）。未知稀有度（老调用方传 -1）退回只按 id 判。
///
/// 实现要点：按类别给权重做稳定降序排列（同权重保持原序 = "从左到右"）。
/// </summary>
internal static class WakuuPriorityPicking
{
    // 与游戏枚举 MegaCrit.Sts2.Core.Entities.Cards.CardType 的取值保持一致（纯函数里用 int 避免依赖游戏类型）
    public const int CardTypeNone = 0;
    public const int CardTypeAttack = 1;
    public const int CardTypeSkill = 2;
    public const int CardTypePower = 3;
    public const int CardTypeStatus = 4;
    public const int CardTypeCurse = 5;
    public const int CardTypeQuest = 6;

    /// <summary>与游戏枚举 <c>MegaCrit.Sts2.Core.Entities.Cards.CardRarity</c> 的 <c>Basic</c> 一致（纯函数里用 int）。</summary>
    public const int CardRarityBasic = 1;

    /// <summary>Transform 场景硬排除类别的权重（远低于任何可选项）。</summary>
    private const int ExcludedPriority = -100;

    /// <summary>
    /// 复制类来源的类型名关键词（§9.1 ★★）：原版 DualWield 用自定义 SelectionScreenPrompt，
    /// prefs loc key 识别不到复制语义，只能靠 source 类型名。mod 复制卡按含复制/镜像语义的关键词推断。
    /// </summary>
    private static readonly string[] CopySourceTypeNameKeywords =
    {
        "DualWield",
        "Copy",
        "Duplicate",
        "Echo",
        "Clone",
        "Double",
        "Mirror",
    };

    /// <summary>
    /// 手牌选牌场景判定（可行性分析 §9.1 ★★）：FromHand 的 source 类型名 + prefs 标题 loc key → 场景。
    /// 两条线索独立兜底，任一命中即返回：
    /// - prefs loc key：TO_EXHAUST → Exhaust；TO_REMOVE → Remove；TO_TRANSFORM → Transform；
    ///   TO_DISCARD → Discard（杂技/预谋/赌徒芯片/行商之手等弃牌入口）。
    ///   （原版 Brand / 保暖手套 / 暴政之力 消耗用 ExhaustSelectionPrompt；熵 / 离去 用 TransformSelectionPrompt）
    /// - source 类型名：含复制语义关键词 → Copy（原版 DualWield 复制攻击/能力牌，标题是自定义的）；
    ///   含 Exhaust → Exhaust（**不是** Remove，见 r365 的分割说明）。
    /// 未知 → Unknown（维持既有 cardPickMode 策略，不越权）。
    /// prefsLocKey 建议传 "LocTable/LocEntryKey"（如 card_selection/TO_EXHAUST），纯 key 亦可。
    /// </summary>
    public static WakuuPickScenario ClassifyHandScenario(string? sourceTypeName, string? prefsLocKey)
    {
        // 线索 1：prefs 标题 loc key（游戏 CardSelectorPrefs 预设，确定性最高）
        if (!string.IsNullOrEmpty(prefsLocKey))
        {
            if (prefsLocKey.Contains("TO_TRANSFORM", StringComparison.Ordinal))
            {
                return WakuuPickScenario.Transform;
            }

            // r365：消耗与删除分场景 —— 只有**永久删除**才把任务牌排到最后。
            if (prefsLocKey.Contains("TO_EXHAUST", StringComparison.Ordinal))
            {
                return WakuuPickScenario.Exhaust;
            }

            if (prefsLocKey.Contains("TO_REMOVE", StringComparison.Ordinal))
            {
                return WakuuPickScenario.Remove;
            }

            if (prefsLocKey.Contains("TO_DISCARD", StringComparison.Ordinal))
            {
                return WakuuPickScenario.Discard;
            }
        }

        // 线索 2：source 类型名（Copy 无专用 loc key，靠来源模型识别；mod 卡按语义关键词推断）
        if (!string.IsNullOrEmpty(sourceTypeName))
        {
            foreach (string keyword in CopySourceTypeNameKeywords)
            {
                if (sourceTypeName.Contains(keyword, StringComparison.Ordinal))
                {
                    return WakuuPickScenario.Copy;
                }
            }

            if (sourceTypeName.Contains("Exhaust", StringComparison.Ordinal))
            {
                return WakuuPickScenario.Exhaust;
            }
        }

        return WakuuPickScenario.Unknown;
    }

    /// <summary>
    /// 按卡 id 与 CardType 枚举值把卡归入优先级类别。
    /// cardType 传 (int)CardModel.Type；id 传 CardModel.Id.Entry（裸 id，含 STRIKE/DEFEND 等命名）；
    /// isSly 传 CardModel.IsSlyThisTurn（带奇巧标签或被效果临时赋予奇巧，优先级最高优先被弃）；
    /// rarity 传 (int)CardModel.Rarity（**强烈建议传**，见下面的"基础卡"口径）。
    ///
    /// ⚠ **基础打击/防御必须同时满足"id 含 STRIKE/DEFEND"和"稀有度 = Basic"**（2026-11-28 第三刀）：
    /// 只按 id 子串会误伤 **POMMEL_STRIKE（剑柄打击）/ SETUP_STRIKE** 这类名字里带 STRIKE 的正常牌 ——
    /// 实机 r412 用户报「现在不删防御，把过渡牌删了」，真凶就是它们被归成了基础打击（权重 5 &gt; 防御 4）。
    /// 原版基础卡（各角色的 Strike/Defend）稀有度都是 `CardRarity.Basic`，而 PommelStrike 是 Common。
    /// 兼容口径：<paramref name="rarity"/> 传 -1（默认 / 老调用方）时退回只按 id 判断。
    /// </summary>
    public static WakuuCardKind ClassifyCard(string? id, int cardType, bool isSly = false, int rarity = -1)
    {
        if (isSly)
        {
            return WakuuCardKind.Sly;
        }

        if (cardType == CardTypeCurse)
        {
            // r400：【愧疚】会在 5 场战斗后自己离场 ⇒ 删除场景里单独降档（其它场景同普通诅咒）。
            return WakuuCardId.IsSelfRemovingCurseId(id)
                ? WakuuCardKind.SelfRemovingCurse
                : WakuuCardKind.Curse;
        }

        if (cardType == CardTypeStatus)
        {
            return WakuuCardKind.Status;
        }

        if (cardType == CardTypeQuest)
        {
            return WakuuCardKind.Quest;
        }

        bool basicRarity = rarity < 0 || rarity == CardRarityBasic;

        if (cardType == CardTypeAttack && basicRarity && WakuuCardId.IsStrikeId(id))
        {
            return WakuuCardKind.BasicStrike;
        }

        if (cardType == CardTypeSkill && basicRarity && WakuuCardId.IsDefendId(id))
        {
            return WakuuCardKind.BasicDefend;
        }

        return WakuuCardKind.Other;
    }

    /// <summary>
    /// 按场景对候选做优先级降序排序，返回**下标列表**（调用方取前 N 个）。
    /// 稳定排序 → 同优先级保持原序（"其余从左到右"）。
    /// Unknown 场景直接返回原序（0..N-1）。
    /// </summary>
    /// <param name="transitionScores">
    /// 可选：**删除 / 变化**两个场景的「过渡牌」次级分值（下标对齐 kinds，0 = 不是过渡牌）。
    /// 过渡牌 = 「一层抓取率高、二/三层抓取率低的牌」（<see cref="WakuuTransitionCardTier"/>），按落差降序。
    /// <list type="bullet">
    /// <item>删除（2026-11-18）：过渡牌先删；</item>
    /// <item>变化（2026-11-20）：打击 → 防御 → **过渡牌** → 其余，只排在"其余"档之内。</item>
    /// </list>
    /// 它只在**同一优先级档内的「其余」**之间参与比较 —— 诅咒 / 状态 / 打击 / 防御 / 任务牌的
    /// 硬规则一个字不动（见 <see cref="PriorityOf"/>）。其它场景传 null 即可。
    /// </param>
    /// <param name="fixedTargetTransform">
    /// 仅 Transform 场景有意义（2026-11-23）：本次变化的**结果是"指定的一张牌"**（如【离去】→【仆从打击】）
    /// ⇒ 改按「诅咒 &gt; 状态 &gt; 打击 &gt; 防御 &gt; 其余」排（结果与变掉哪张无关，这时该把最烂的牌换掉）。
    /// 随机变化 / 判不出来的来源保持 <c>false</c>（旧顺序）。
    /// </param>
    /// <param name="enchantedFlags">
    /// 可选：**删除**场景的「已附魔」标记（下标对齐 kinds，true = 这张牌已有附魔）。
    /// 2026-11-28 用户口径（两轮）：**附魔过的牌价值更高**，删除时要往后退：
    /// <list type="bullet">
    /// <item>已附魔的**打击 / 防御降一档**（打 5→4、防 4→3）—— 实机 r411 用户报「还有防御的情况下
    ///   删了附魔过的打击」⇒ 现在未附魔防御会排在已附魔打击前面；</item>
    /// <item>同档内再按「未附魔优先」比一次（<c>ThenBy</c>），并排在「过渡牌」分值**之前** ——
    ///   别让过渡牌分值把一张已附魔的牌顶到前面去。</item>
    /// </list>
    /// 其它档位（诅咒/状态/愧疚/其余/任务）的档位一个字不动（诅咒与状态本来就不能附魔）。
    /// 其它场景传 null 即可（该口径只在删除场景确认过）。
    /// </param>
    public static List<int> RankIndicesByScenario(
        WakuuPickScenario scenario,
        IReadOnlyList<WakuuCardKind> kinds,
        IReadOnlyList<double>? transitionScores = null,
        bool fixedTargetTransform = false,
        IReadOnlyList<bool>? enchantedFlags = null)
    {
        int count = kinds?.Count ?? 0;
        List<int> indices = new(count);
        for (int i = 0; i < count; i++)
        {
            indices.Add(i);
        }

        if (scenario == WakuuPickScenario.Unknown)
        {
            return indices;
        }

        // 容忍外部传 null（防御性），count 已在上面取到 0 时直接返回空序
        IReadOnlyList<WakuuCardKind> effectiveKinds = kinds ?? Array.Empty<WakuuCardKind>();
        return indices
            .OrderByDescending((i) => RankPriorityOf(
                scenario, effectiveKinds[i], fixedTargetTransform, IsEnchantedForTieBreak(scenario, enchantedFlags, i)))
            .ThenBy((i) => IsEnchantedForTieBreak(scenario, enchantedFlags, i) ? 1 : 0)
            .ThenByDescending((i) => SecondaryScoreOf(scenario, transitionScores, i))
            .ToList();
    }

    /// <summary>
    /// 「这张牌是否已有附魔」的次级比较（2026-11-28）。只在**删除**场景生效：
    /// false（未附魔）排在 true（已附魔）前面 ⇒ 同档里先删没附魔的那张。
    /// </summary>
    private static bool IsEnchantedForTieBreak(
        WakuuPickScenario scenario,
        IReadOnlyList<bool>? enchantedFlags,
        int index)
    {
        if (scenario != WakuuPickScenario.Remove
            || enchantedFlags == null
            || index < 0
            || index >= enchantedFlags.Count)
        {
            return false;
        }

        return enchantedFlags[index];
    }

    /// <summary>
    /// 排序用的档位值（2026-11-28 第二刀）：删除场景里**已附魔的打击/防御降一档**。
    ///
    /// 为什么不是"同档再比一次"就够：实机 r411 用户报「还有防御的情况下删了一张已附魔的打击」——
    /// 打击(5) 本来就高于防御(4)，同档比较永远轮不到它。所以把已附魔的打击/防御各降 1
    /// （打 5→4、防 4→3）⇒ 已附魔打击与未附魔防御同档，再靠 `ThenBy(未附魔优先)` 判给防御。
    ///
    /// ⚠ 只动这两档：诅咒/状态本来就不能附魔（`EnchantmentModel.CanEnchant` 排除 Status/Curse/Quest），
    /// 「其余」档不降（降了会掉到任务牌下面，违背 r353「尽量不删任务牌」）。
    /// </summary>
    private static int RankPriorityOf(
        WakuuPickScenario scenario,
        WakuuCardKind kind,
        bool fixedTargetTransform,
        bool enchanted)
    {
        int priority = PriorityOf(scenario, kind, fixedTargetTransform);
        if (scenario == WakuuPickScenario.Remove
            && enchanted
            && (kind == WakuuCardKind.BasicStrike || kind == WakuuCardKind.BasicDefend))
        {
            return priority - 1;
        }

        return priority;
    }

    /// <summary>同一优先级档内的次级比较分值（过渡牌：删除 / 变化两个场景用它）。</summary>
    private static double SecondaryScoreOf(
        WakuuPickScenario scenario,
        IReadOnlyList<double>? transitionScores,
        int index)
    {
        // 删除 = 过渡牌先删；变化 =「打击 → 防御 → **过渡牌** → 其余」里过渡牌先变（用户 2026-11-20）。
        // 其它场景一律不参与（弃牌 / 消耗 / 复制有自己的档位表）。
        if (scenario != WakuuPickScenario.Remove && scenario != WakuuPickScenario.Transform)
        {
            return 0.0;
        }

        if (transitionScores == null || index < 0 || index >= transitionScores.Count)
        {
            return 0.0;
        }

        double score = transitionScores[index];
        return double.IsNaN(score) || double.IsInfinity(score) || score <= 0 ? 0.0 : score;
    }

    private static int PriorityOf(WakuuPickScenario scenario, WakuuCardKind kind, bool fixedTargetTransform)
    {
        return scenario switch
        {
            // 删除：坏牌优先被删（奇巧是正面牌，不优先删）。
            // r353（用户口径「瓦库尽量不删任务牌」）：任务牌排到**最后**（0 < 其余 1）——
            // 删除是不可逆的，任务牌删掉可能断掉线索，宁可先删一张普通牌。
            // 2026-11-18 追加「过渡牌」次级档：一层抓取率高、二/三层低的牌（其余档内）按落差降序先删，
            // 由 rank 的 ThenByDescending 处理 —— 这里只保证它们的**档位**仍然是"其余"，
            // 不会越级盖过诅咒/状态/打击/防御，也不会掉到任务牌下面。
            WakuuPickScenario.Remove => kind switch
            {
                WakuuCardKind.Curse => 8,
                WakuuCardKind.Status => 7,
                WakuuCardKind.BasicStrike => 5,
                WakuuCardKind.BasicDefend => 4,
                // r400：【愧疚】自己 5 场战斗后会从牌组消失 ⇒ 删它等于白烧一次删除机会，
                // 排到 打击/防御 之后（但仍在「其余」之前 —— 宁可删它也不删一张能用的牌）。
                WakuuCardKind.SelfRemovingCurse => 3,
                WakuuCardKind.Quest => 0,
                _ => 1,
            },

            // 消耗（r365，用户 2026-11-17 口径）：**保持 r353 之前的排位** ——
            // 「战斗中消耗任务牌不影响战斗外任务牌使用」，没有删除那种不可逆代价，
            // 所以任务牌仍然排在诅咒/状态之后、打击/防御之前（4 > 3 > 2）。
            // 【愧疚】在这里与普通诅咒同档（消耗/弃牌都不是"永久删掉"，没有白烧一说）。
            WakuuPickScenario.Exhaust => kind switch
            {
                WakuuCardKind.Curse => 6,
                WakuuCardKind.SelfRemovingCurse => 6,
                WakuuCardKind.Status => 5,
                WakuuCardKind.Quest => 4,
                WakuuCardKind.BasicStrike => 3,
                WakuuCardKind.BasicDefend => 2,
                _ => 1,
            },

            // 复制：首选非坏牌（奇巧算好牌）；全坏时按"防御→打击→任务→状态→诅咒"倒序（Defend 权重最高）
            WakuuPickScenario.Copy => kind switch
            {
                WakuuCardKind.Other => 10,
                WakuuCardKind.Sly => 10,
                WakuuCardKind.BasicDefend => 5,
                WakuuCardKind.BasicStrike => 4,
                WakuuCardKind.Quest => 3,
                WakuuCardKind.Status => 2,
                WakuuCardKind.Curse => 1,
                WakuuCardKind.SelfRemovingCurse => 1,
                _ => 0,
            },

            // 变化（**固定目标**，2026-11-23 用户口径）：结果是"指定的一张牌"（如【离去】→【仆从打击】），
            // 与变掉哪张无关 ⇒ 这时该"把最烂的牌换掉"：诅咒 > 状态 > 打击 > 防御 > 其余。
            // 任务牌（断线索）/奇巧（丢白嫖）仍硬排除。
            // ⚠ 随机变化**不能**这么排：变诅咒只会变成另一个诅咒（同池），等于白花一次变化 ⇒ 走下面那条。
            WakuuPickScenario.Transform when fixedTargetTransform => kind switch
            {
                WakuuCardKind.Curse => 6,
                WakuuCardKind.SelfRemovingCurse => 6,
                WakuuCardKind.Status => 5,
                WakuuCardKind.BasicStrike => 3,
                WakuuCardKind.BasicDefend => 2,
                WakuuCardKind.Other => 1,
                _ => ExcludedPriority,
            },

            // 变化（随机）：优先变掉平庸的打击/防御；诅咒/状态/任务/奇巧硬排除（变掉奇巧会失去白嫖机制）
            WakuuPickScenario.Transform => kind switch
            {
                WakuuCardKind.BasicStrike => 3,
                WakuuCardKind.BasicDefend => 2,
                WakuuCardKind.Other => 1,
                _ => ExcludedPriority,
            },

            // 弃牌：奇巧牌丢弃后本回合自动打出（白嫖），优先丢；其次坏牌优先
            WakuuPickScenario.Discard => kind switch
            {
                WakuuCardKind.Sly => 7,
                WakuuCardKind.Curse => 6,
                WakuuCardKind.SelfRemovingCurse => 6,
                WakuuCardKind.Status => 5,
                WakuuCardKind.Quest => 4,
                WakuuCardKind.BasicStrike => 3,
                WakuuCardKind.BasicDefend => 2,
                _ => 1,
            },

            _ => 0,
        };
    }
}

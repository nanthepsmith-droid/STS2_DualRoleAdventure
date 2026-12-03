using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 智能选牌优先级纯函数测试（可行性分析 §9.2 规则表）。
/// 覆盖：卡牌类别归类、删除/复制/变化三场景的优先级排序、同权重保持原序、硬排除。
/// </summary>
[TestFixture]
public class PriorityPickingTests
{
    private static WakuuCardKind K(string? id, int cardType) => WakuuPriorityPicking.ClassifyCard(id, cardType);

    private const int ATK = WakuuPriorityPicking.CardTypeAttack;
    private const int SKL = WakuuPriorityPicking.CardTypeSkill;
    private const int STA = WakuuPriorityPicking.CardTypeStatus;
    private const int CUR = WakuuPriorityPicking.CardTypeCurse;
    private const int QST = WakuuPriorityPicking.CardTypeQuest;

    // ---------------------------------------------------------------
    // ClassifyCard：id + CardType 枚举值 → 优先级类别
    // ---------------------------------------------------------------

    [TestCase("CURSE_OF_THE_BELL", CUR, 5)] // WakuuCardKind.Curse
    [TestCase("GUILTY", CUR, 7)]            // SelfRemovingCurse（【愧疚】5 场战斗后自己消失）
    [TestCase("BURN", STA, 4)]              // Status
    [TestCase("STRIKE_IRONCLAD", ATK, 2)]   // BasicStrike
    [TestCase("DEFEND_SILENT", SKL, 1)]     // BasicDefend
    [TestCase("FLAME_BARRIER", SKL, 0)]     // Other
    [TestCase("UPPERCUT", ATK, 0)]          // Other
    [TestCase("NEOW_QUEST", QST, 3)]        // Quest
    [TestCase(null, ATK, 0)]                // Other
    public void ClassifyCard_按类型与id归类(string? id, int cardType, int expectedKind)
    {
        // WakuuCardKind 为 internal，公开签名用 int 传参（与枚举取值一致）避免可访问性不一致
        Assert.That(K(id, cardType), Is.EqualTo((WakuuCardKind)expectedKind));
    }

    [TestCase(ATK, "STRIKE", 2)]
    [TestCase(ATK, "strike+", 2)]
    [TestCase(SKL, "DEFEND", 1)]
    [TestCase(ATK, "SOMETHING_STRIKE_LIKE", 2)]
    public void ClassifyCard_大小写不敏感且id含关键字即命中(int cardType, string id, int expectedKind)
    {
        Assert.That(K(id, cardType), Is.EqualTo((WakuuCardKind)expectedKind));
    }

    // 2026-11-28（r412 实机后第三刀）：只按 id 子串会把 POMMEL_STRIKE / SETUP_STRIKE 这类
    // 名字里带 STRIKE 的正常牌误判成"基础打击"（权重 5 > 防御 4）⇒ 用户报"不删防御删过渡牌"。
    // 口径 = 基础打击/防御必须 **稀有度 = Basic**（原版 Strike/Defend 都是 Basic，PommelStrike 是 Common）。
    [TestCase("STRIKE_IRONCLAD", ATK, 1, 2)]   // Basic ⇒ BasicStrike
    [TestCase("DEFEND_IRONCLAD", SKL, 1, 1)]   // Basic ⇒ BasicDefend
    [TestCase("POMMEL_STRIKE", ATK, 2, 0)]     // Common ⇒ Other
    [TestCase("SETUP_STRIKE", ATK, 2, 0)]      // Common ⇒ Other
    // 2026-12-03 防御侧对称核对：原版 `ULTIMATE_DEFEND`（终极防御）是 Uncommon，
    // 名字里带 DEFEND 但**不是**基础防御（11 格挡的正常牌）。
    [TestCase("ULTIMATE_DEFEND", SKL, 4, 0)]   // Uncommon ⇒ Other
    [TestCase("ULTIMATE_STRIKE", ATK, 4, 0)]   // Uncommon ⇒ Other
    [TestCase("POMMEL_STRIKE", ATK, -1, 2)]    // 未知稀有度 ⇒ 退回旧口径（只按 id）
    public void ClassifyCard_基础卡必须稀有度Basic(string id, int cardType, int rarity, int expectedKind)
    {
        Assert.That(
            WakuuPriorityPicking.ClassifyCard(id, cardType, isSly: false, rarity: rarity),
            Is.EqualTo((WakuuCardKind)expectedKind));
    }

    [Test]
    public void Remove_名字带STRIKE的普通攻击牌_让给基础防御()
    {
        // 实机 r412：牌组里有 POMMEL_STRIKE（剑柄打击）与基础防御 ⇒ 该删防御。
        List<WakuuCardKind> kinds = new()
        {
            WakuuPriorityPicking.ClassifyCard("POMMEL_STRIKE", ATK, isSly: false, rarity: 2),   // Common
            WakuuPriorityPicking.ClassifyCard("DEFEND_IRONCLAD", SKL, isSly: false, rarity: 1), // Basic
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Remove, kinds);
        Assert.That(ranked, Is.EqualTo(new[] { 1, 0 }), "基础防御先删，普通攻击牌归「其余」");
    }

    // ---------------------------------------------------------------
    // Remove（删除）：Curse > Status > Strike > 基础防御 > 其余 > Quest
    // （r353 用户口径：瓦库「尽量不删任务牌」⇒ 任务牌从第三位挪到**最后**）
    // Exhaust（消耗）：Curse > Status > Quest > Strike > 基础防御 > 其余
    // （r365 用户口径：战斗内消耗任务牌不影响战斗外使用 ⇒ 消耗保持原位）
    // ---------------------------------------------------------------

    [Test]
    public void Remove_诅咒优先于一切()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),
            K("CURSE_OF_THE_BELL", CUR),
            K("STRIKE_IRONCLAD", ATK),
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Remove, kinds);
        Assert.That(ranked[0], Is.EqualTo(1)); // 诅咒
    }

    [Test]
    public void Remove_全类型按规则表排序()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),     // Other → 最低
            K("CURSE_OF_THE_BELL", CUR), // Curse → 最高
            K("BURN", STA),              // Status
            K("DEFEND_SILENT", SKL),     // BasicDefend
            K("STRIKE_IRONCLAD", ATK),   // BasicStrike
            K("NEOW_QUEST", QST),        // Quest
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Remove, kinds);
        Assert.That(ranked, Is.EqualTo(new[] { 1, 2, 4, 3, 0, 5 }));
    }

    [Test]
    public void Remove_任务牌排到最后_有普通牌时绝不先删任务牌()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("NEOW_QUEST", QST),        // Quest → 最低
            K("FLAME_BARRIER", SKL),     // Other
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Remove, kinds);
        Assert.That(ranked, Is.EqualTo(new[] { 1, 0 }), "先删普通牌，任务牌最后才动");
    }

    [Test]
    public void Exhaust_任务牌保持原位_排在打击与防御之前()
    {
        // r365：消耗和删除分场景 —— 战斗中消耗任务牌不影响战斗外任务，不该被排到最后。
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),     // Other → 最低
            K("CURSE_OF_THE_BELL", CUR), // Curse → 最高
            K("BURN", STA),              // Status
            K("NEOW_QUEST", QST),        // Quest → 第三档（4）
            K("STRIKE_IRONCLAD", ATK),   // BasicStrike → 3
            K("DEFEND_SILENT", SKL),     // BasicDefend → 2
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Exhaust, kinds);
        Assert.That(ranked, Is.EqualTo(new[] { 1, 2, 3, 4, 5, 0 }), "诅咒 > 状态 > 任务 > 打击 > 防御 > 其余");

        List<WakuuCardKind> questVsStrike = new()
        {
            K("STRIKE_IRONCLAD", ATK),
            K("NEOW_QUEST", QST),
        };
        Assert.That(
            WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Exhaust, questVsStrike),
            Is.EqualTo(new[] { 1, 0 }),
            "消耗时任务牌仍然先于打击");
    }

    [Test]
    public void Remove_同优先级保持原序_从左到右()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),
            K("BLOCK_UP", SKL),
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Remove, kinds);
        Assert.That(ranked, Is.EqualTo(new[] { 0, 1 }));
    }

    // ---------------------------------------------------------------
    // Remove 的「过渡牌」次级档（用户 2026-11-18 口径）：
    //   诅咒 > 状态 > 打击 > 基础防御 > 过渡牌（一层抓取率高、二/三层低，按落差降序） > 其余 > 任务牌
    // ---------------------------------------------------------------

    [Test]
    public void Remove_过渡牌按落差降序_但排在打击防御之后()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),     // Other，不是过渡牌（分值 0）
            K("ANGER", ATK),             // Other，过渡牌（落差大）—— 注意 id 不能含 STRIKE，否则会归到 BasicStrike
            K("CLOTHESLINE", ATK),       // Other，过渡牌（落差小）
            K("STRIKE_IRONCLAD", ATK),   // BasicStrike
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Remove, kinds, new double[] { 0.0, 0.62, 0.31, 0.0 });

        Assert.That(ranked, Is.EqualTo(new[] { 3, 1, 2, 0 }), "打击 > 过渡牌(落差 0.62 → 0.31) > 其余");
    }

    [Test]
    public void Remove_过渡牌分值不越级_诅咒与任务牌硬规则不变()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("NEOW_QUEST", QST),        // Quest → 永远最后
            K("CURSE_OF_THE_BELL", CUR), // Curse → 永远第一
            K("ANGER", ATK),             // Other，过渡牌分值拉满 1.0
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Remove, kinds, new double[] { 0.0, 0.0, 1.0 });

        Assert.That(ranked, Is.EqualTo(new[] { 1, 2, 0 }), "诅咒仍第一；过渡牌上不去、任务牌下不来");
    }

    [Test]
    public void Remove_无过渡牌分值_行为与旧版完全一致()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),
            K("CURSE_OF_THE_BELL", CUR),
            K("STRIKE_IRONCLAD", ATK),
        };

        List<int> withoutScores = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Remove, kinds);
        List<int> allZero = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Remove, kinds, new double[] { 0.0, 0.0, 0.0 });

        Assert.That(withoutScores, Is.EqualTo(new[] { 1, 2, 0 }));
        Assert.That(allZero, Is.EqualTo(withoutScores));
    }

    // ---------------------------------------------------------------
    // Remove 的「附魔往后退」（用户 2026-11-28 两轮口径）：
    //   ① 同档内优先删未附魔 → ② 已附魔的打击/防御各降一档（打 5→4、防 4→3）。
    //   起因：r411 实机「还有防御的情况下删了附魔过的打击」（防御 4 < 打击 5，同档比较轮不到它）。
    // ---------------------------------------------------------------

    [Test]
    public void Remove_同档打击_优先删未附魔的那张()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("STRIKE_IRONCLAD", ATK),   // 已附魔
            K("STRIKE_IRONCLAD", ATK),   // 未附魔
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Remove,
            kinds,
            transitionScores: null,
            fixedTargetTransform: false,
            enchantedFlags: new[] { true, false });

        Assert.That(ranked, Is.EqualTo(new[] { 1, 0 }), "未附魔的打击先删");
    }

    [Test]
    public void Remove_已附魔打击让给未附魔防御_实机r411场景()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("STRIKE_IRONCLAD", ATK),     // 已附魔（降一档 ⇒ 4）
            K("DEFEND_IRONCLAD", SKL),     // 未附魔（防御 4）
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Remove,
            kinds,
            transitionScores: null,
            fixedTargetTransform: false,
            enchantedFlags: new[] { true, false });

        Assert.That(ranked, Is.EqualTo(new[] { 1, 0 }), "未附魔防御先删，不动已附魔的打击");
    }

    [Test]
    public void Remove_已附魔打击仍优先于未附魔的普通牌()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),       // 未附魔，但不是打击/防御（其余 = 1）
            K("STRIKE_IRONCLAD", ATK),     // 已附魔打击（5−1 = 4）
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Remove,
            kinds,
            transitionScores: null,
            fixedTargetTransform: false,
            enchantedFlags: new[] { false, true });

        Assert.That(ranked, Is.EqualTo(new[] { 1, 0 }), "降一档后仍是垃圾牌，不越到普通牌后面");
    }

    [Test]
    public void Remove_已附魔防御仍优先于未附魔普通牌与任务牌()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("NEOW_QUEST", QST),          // 任务牌（永远最后，不能因为附魔被顶到前面）
            K("DEFEND_IRONCLAD", SKL),     // 已附魔防御（4−1 = 3）
            K("FLAME_BARRIER", SKL),       // 未附魔其余（1）
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Remove,
            kinds,
            transitionScores: null,
            fixedTargetTransform: false,
            enchantedFlags: new[] { false, true, false });

        Assert.That(ranked, Is.EqualTo(new[] { 1, 2, 0 }), "已附魔防御 > 其余 > 任务牌");
    }

    [Test]
    public void Remove_附魔优先比较排在过渡牌分值之前()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),       // 已附魔，其余档，过渡牌分值 0.9
            K("BLOCK_UP", SKL),            // 未附魔，其余档，无过渡牌分值
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Remove,
            kinds,
            transitionScores: new[] { 0.9, 0.0 },
            fixedTargetTransform: false,
            enchantedFlags: new[] { true, false });

        Assert.That(ranked, Is.EqualTo(new[] { 1, 0 }), "过渡牌分值不能把已附魔的牌顶到前面");
    }

    [Test]
    public void Remove_附魔不越级_诅咒仍然先删()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("STRIKE_IRONCLAD", ATK),   // 未附魔打击
            K("CURSE_OF_THE_BELL", CUR), // 已附魔诅咒
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Remove,
            kinds,
            transitionScores: null,
            fixedTargetTransform: false,
            enchantedFlags: new[] { false, true });

        Assert.That(ranked, Is.EqualTo(new[] { 1, 0 }), "档位优先：诅咒（哪怕附魔过）仍先删");
    }

    [Test]
    public void 附魔次级比较只对删除场景生效()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),
            K("BLOCK_UP", SKL),
        };
        bool[] enchanted = { true, false };

        List<int> transform = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Transform, kinds, null, false, enchanted);
        List<int> exhaust = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Exhaust, kinds, null, false, enchanted);

        Assert.That(transform, Is.EqualTo(new[] { 0, 1 }), "变化场景不看附魔（保持原序）");
        Assert.That(exhaust, Is.EqualTo(new[] { 0, 1 }), "消耗场景不看附魔（保持原序）");
    }

    [Test]
    public void 过渡牌分值只对删除场景生效()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),
            K("ANGER", ATK),
        };

        // 消耗场景：两张都是 Other ⇒ 分值不该改动顺序（稳定原序 0,1）
        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Exhaust, kinds, new double[] { 0.0, 0.9 });

        Assert.That(ranked, Is.EqualTo(new[] { 0, 1 }));
    }

    // ---------------------------------------------------------------
    // Copy（复制）：首选非坏牌；候选全坏时倒序 防御>打击>任务>状态>诅咒
    // ---------------------------------------------------------------

    [Test]
    public void Copy_首选非坏牌()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("STRIKE_IRONCLAD", ATK),   // 坏牌
            K("FLAME_BARRIER", SKL),     // 好牌 → 应首选
            K("DEFEND_SILENT", SKL),     // 坏牌
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Copy, kinds);
        Assert.That(ranked[0], Is.EqualTo(1));
    }

    [Test]
    public void Copy_候选全坏时倒序_防御打击任务状态诅咒()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("BURN", STA),              // Status
            K("CURSE_OF_THE_BELL", CUR), // Curse
            K("DEFEND_SILENT", SKL),     // BasicDefend → 倒序最高
            K("STRIKE_IRONCLAD", ATK),   // BasicStrike
            K("NEOW_QUEST", QST),        // Quest
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Copy, kinds);
        // Defend(2) > Strike(3) > Quest(4) > Status(0) > Curse(1)
        Assert.That(ranked, Is.EqualTo(new[] { 2, 3, 4, 0, 1 }));
    }

    [Test]
    public void Copy_混编时坏牌全部排在好牌之后()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("STRIKE_IRONCLAD", ATK),
            K("FLAME_BARRIER", SKL),
            K("CURSE_OF_THE_BELL", CUR),
            K("BLOCK_UP", SKL),
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Copy, kinds);
        Assert.That(ranked, Is.EqualTo(new[] { 1, 3, 0, 2 }));
    }

    // ---------------------------------------------------------------
    // Transform（变化）：Strike > Defend > 过渡牌 > 其余；硬排除 Curse/Status/Quest
    // （过渡牌 = 2026-11-20 追加，复用删牌那条 WakuuTransitionCardTier）
    // ---------------------------------------------------------------

    [Test]
    public void Transform_优先变掉打击与防御()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),     // Other
            K("STRIKE_IRONCLAD", ATK),   // Strike → 最高
            K("DEFEND_SILENT", SKL),     // Defend
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Transform, kinds);
        Assert.That(ranked, Is.EqualTo(new[] { 1, 2, 0 }));
    }

    [Test]
    public void Transform_硬排除类别垫底_但存在可选项时不会被选中()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("CURSE_OF_THE_BELL", CUR),
            K("FLAME_BARRIER", SKL),
            K("BURN", STA),
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Transform, kinds);
        Assert.That(ranked[0], Is.EqualTo(1)); // 只选 Other
    }

    [Test]
    public void Transform_过渡牌排在其余之前_但不上越打击与防御()
    {
        // 用户 2026-11-20：打击 → 防御 → **过渡牌** → 其余。
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),     // Other，不是过渡牌
            K("ANGER", ATK),             // Other，过渡牌（落差 0.60）
            K("STRIKE_IRONCLAD", ATK),   // BasicStrike → 最高
            K("DEFEND_SILENT", SKL),     // BasicDefend
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Transform, kinds, new double[] { 0.0, 0.60, 0.0, 0.0 });

        Assert.That(ranked, Is.EqualTo(new[] { 2, 3, 1, 0 }), "打击 > 防御 > 过渡牌 > 其余");
    }

    [Test]
    public void Transform_过渡牌按落差降序_同掉不越级盖过硬排除()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("CURSE_OF_THE_BELL", CUR), // 硬排除：给它过渡分值也上不来
            K("UPPERCUT", ATK),          // Other，过渡牌（落差 0.30）
            K("CLOTHESLINE", ATK),       // Other，过渡牌（落差 0.75）
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Transform, kinds, new double[] { 1.0, 0.30, 0.75 });

        Assert.That(ranked, Is.EqualTo(new[] { 2, 1, 0 }), "落差大的先变；诅咒永远垫底");
    }

    [Test]
    public void Transform_没有过渡分值时行为不变_从左到右()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),
            K("UPPERCUT", ATK),
        };

        Assert.That(
            WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Transform, kinds),
            Is.EqualTo(new[] { 0, 1 }));
    }

    // ---------------------------------------------------------------
    // Transform + **固定目标**（2026-11-23 用户口径）：结果是"指定的一张牌"（如【离去】→【仆从打击】），
    // 变掉哪张与结果无关 ⇒ 改按「诅咒 > 状态 > 打击 > 防御 > 其余」——把最烂的牌换掉。
    // ---------------------------------------------------------------

    [Test]
    public void Transform_固定目标时诅咒与状态排在打击防御之前()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("STRIKE_IRONCLAD", ATK),   // BasicStrike
            K("BURN", STA),              // Status
            K("CURSE_OF_THE_BELL", CUR), // Curse
            K("DEFEND_SILENT", SKL),     // BasicDefend
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Transform, kinds, transitionScores: null, fixedTargetTransform: true);

        Assert.That(ranked, Is.EqualTo(new[] { 2, 1, 0, 3 }), "诅咒 > 状态 > 打击 > 防御");
    }

    [Test]
    public void Transform_固定目标时任务牌与奇巧仍硬排除()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("NEOW_QUEST", QST),                                              // 任务牌：变掉可能断线索
            WakuuPriorityPicking.ClassifyCard("SLY_KNIFE", ATK, isSly: true),   // 奇巧：变掉会失去白嫖机制
            K("BURN", STA),
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Transform, kinds, transitionScores: null, fixedTargetTransform: true);

        Assert.That(ranked[0], Is.EqualTo(2), "只剩状态牌可挑");
        Assert.That(ranked, Is.EqualTo(new[] { 2, 0, 1 }), "任务/奇巧垫底（原序保持）");
    }

    [Test]
    public void Transform_随机变化保持打击优先_不受固定目标改口径影响()
    {
        // 随机变化时变诅咒只会变成另一个诅咒（同池）⇒ 必须仍然先变打击。
        List<WakuuCardKind> kinds = new()
        {
            K("CURSE_OF_THE_BELL", CUR),
            K("BURN", STA),
            K("STRIKE_IRONCLAD", ATK),
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Transform, kinds);

        Assert.That(ranked, Is.EqualTo(new[] { 2, 0, 1 }));
    }

    // ---------------------------------------------------------------
    // Unknown：原序返回
    // ---------------------------------------------------------------

    [Test]
    public void Unknown_返回原序()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("CURSE_OF_THE_BELL", CUR),
            K("FLAME_BARRIER", SKL),
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Unknown, kinds);
        Assert.That(ranked, Is.EqualTo(new[] { 0, 1 }));
    }

    [Test]
    public void RankIndicesByScenario_空集合返回空()
    {
        Assert.That(WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Remove, new List<WakuuCardKind>()), Is.Empty);
        Assert.That(WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Remove, null!), Is.Empty);
    }

    [Test]
    public void 排序结果覆盖全部下标无缺失无重复()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("STRIKE_IRONCLAD", ATK),
            K("DEFEND_SILENT", SKL),
            K("FLAME_BARRIER", SKL),
            K("CURSE_OF_THE_BELL", CUR),
            K("BURN", STA),
        };

        foreach (WakuuPickScenario scenario in Enum.GetValues<WakuuPickScenario>())
        {
            List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(scenario, kinds);
            Assert.That(ranked, Is.Unique, $"scenario={scenario}");
            Assert.That(ranked.Order(), Is.EqualTo(Enumerable.Range(0, kinds.Count)), $"scenario={scenario}");
        }
    }

    // ---------------------------------------------------------------
    // ClassifyHandScenario（§9.1 ★★）：FromHand 的 source 类型名 + prefs 标题 loc key → 场景
    // ---------------------------------------------------------------

    [TestCase("card_selection/TO_EXHAUST", "Brand", (int)WakuuPickScenario.Exhaust)]
    [TestCase("card_selection/TO_REMOVE", "SomeRemoval", (int)WakuuPickScenario.Remove)]
    [TestCase("card_selection/TO_TRANSFORM", "EntropyPower", (int)WakuuPickScenario.Transform)]
    [TestCase(null, "DualWield", (int)WakuuPickScenario.Copy)]      // 自定义标题：靠 source 类型名识别
    [TestCase("custom/COPY_ONE", "DualWield", (int)WakuuPickScenario.Copy)] // 非预设标题下靠类型名
    [TestCase("custom/COPY_ONE", "GreedyCopy", (int)WakuuPickScenario.Copy)]
    [TestCase(null, "SonicEcho", (int)WakuuPickScenario.Copy)]
    [TestCase(null, "MirrorImage", (int)WakuuPickScenario.Copy)]
    [TestCase(null, "ExhaustRitual", (int)WakuuPickScenario.Exhaust)] // 类型名含 Exhaust ⇒ 消耗场景
    [TestCase("custom/OTHER_PROMPT", "Acrobatics", (int)WakuuPickScenario.Unknown)]
    [TestCase(null, null, (int)WakuuPickScenario.Unknown)]
    [TestCase(null, "Purity", (int)WakuuPickScenario.Unknown)]
    public void ClassifyHandScenario_按prefs标题与source类型名判定场景(string? prefsLocKey, string? sourceTypeName, int expectedScenario)
    {
        Assert.That(
            WakuuPriorityPicking.ClassifyHandScenario(sourceTypeName, prefsLocKey),
            Is.EqualTo((WakuuPickScenario)expectedScenario));
    }

    [Test]
    public void ClassifyHandScenario_prefs标题优先于source类型名()
    {
        // 预设标题（TO_EXHAUST/TO_TRANSFORM）确定性最高，优先于 source 类型名推断。
        Assert.That(WakuuPriorityPicking.ClassifyHandScenario("DualWield", "card_selection/TO_EXHAUST"),
            Is.EqualTo(WakuuPickScenario.Exhaust));
        Assert.That(WakuuPriorityPicking.ClassifyHandScenario("Brand", "card_selection/TO_TRANSFORM"),
            Is.EqualTo(WakuuPickScenario.Transform));
    }

    [TestCase("card_selection/TO_DISCARD", "Acrobatics", (int)WakuuPickScenario.Discard)]
    [TestCase("card_selection/TO_DISCARD", "GamblingChip", (int)WakuuPickScenario.Discard)]
    [TestCase("card_selection/TO_DISCARD", null, (int)WakuuPickScenario.Discard)]
    public void ClassifyHandScenario_TO_DISCARD归入弃牌场景(string prefsLocKey, string? sourceTypeName, int expectedScenario)
    {
        Assert.That(WakuuPriorityPicking.ClassifyHandScenario(sourceTypeName, prefsLocKey),
            Is.EqualTo((WakuuPickScenario)expectedScenario));
    }

    // ---------------------------------------------------------------
    // r393：**牌组**通用入口（FromDeckGeneric）也按 prompt 标题识别删牌
    //   —— 调用方传 sourceTypeName = null（牌组入口没有 source 模型可看）
    // ---------------------------------------------------------------

    [TestCase("card_selection/TO_REMOVE", (int)WakuuPickScenario.Remove)]
    [TestCase("card_selection/TO_TRANSFORM", (int)WakuuPickScenario.Transform)]
    [TestCase("card_selection/TO_EXHAUST", (int)WakuuPickScenario.Exhaust)]
    [TestCase("custom/WOOD_CARVINGS", (int)WakuuPickScenario.Unknown)]
    [TestCase("", (int)WakuuPickScenario.Unknown)]
    public void 牌组入口按prompt标题判定场景(string prefsLocKey, int expectedScenario)
    {
        // 2026-11-23 实机：商店里一次 TO_REMOVE 选牌走 FromDeckGeneric ⇒ 旧实现按 cardPickMode=last
        // 删掉了「有附魔的能力牌」，而牌组里还有打击/防御。
        Assert.That(
            WakuuPriorityPicking.ClassifyHandScenario(null, prefsLocKey),
            Is.EqualTo((WakuuPickScenario)expectedScenario));
    }

    // ---------------------------------------------------------------
    // Sly（奇巧）：类别归类 + Discard 场景优先级
    // ---------------------------------------------------------------

    [TestCase("FLAME_BARRIER", SKL, true, 6)]  // WakuuCardKind.Sly
    [TestCase("CURSE_OF_THE_BELL", CUR, true, 6)] // 奇巧优先于类型
    [TestCase("FLAME_BARRIER", SKL, false, 0)] // 非奇巧维持原归类
    public void ClassifyCard_奇巧牌归入Sly类别(string? id, int cardType, bool isSly, int expectedKind)
    {
        Assert.That(WakuuPriorityPicking.ClassifyCard(id, cardType, isSly),
            Is.EqualTo((WakuuCardKind)expectedKind));
    }

    [Test]
    public void Discard_奇巧牌优先于一切()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("STRIKE_IRONCLAD", ATK),
            K("FLAME_BARRIER", SKL),
            K("CURSE_OF_THE_BELL", CUR),
            WakuuPriorityPicking.ClassifyCard("SLY_KNIFE", ATK, isSly: true), // 奇巧
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Discard, kinds);
        Assert.That(ranked[0], Is.EqualTo(3)); // 奇巧最优先
    }

    [Test]
    public void Discard_全类型按规则表排序()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),             // Other → 最低
            K("CURSE_OF_THE_BELL", CUR),         // Curse
            K("BURN", STA),                      // Status
            K("DEFEND_SILENT", SKL),             // BasicDefend
            K("STRIKE_IRONCLAD", ATK),           // BasicStrike
            K("NEOW_QUEST", QST),                // Quest
            WakuuPriorityPicking.ClassifyCard("SLY_KNIFE", ATK, isSly: true), // Sly → 最高
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Discard, kinds);
        // Sly(6) > Curse(1) > Status(2) > Quest(5) > Strike(4) > Defend(3) > Other(0)
        Assert.That(ranked, Is.EqualTo(new[] { 6, 1, 2, 5, 4, 3, 0 }));
    }

    [Test]
    public void Discard_无奇巧时坏牌优先()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),
            K("CURSE_OF_THE_BELL", CUR),
            K("STRIKE_IRONCLAD", ATK),
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Discard, kinds);
        Assert.That(ranked, Is.EqualTo(new[] { 1, 2, 0 }));
    }

    // ---------------------------------------------------------------
    // 【愧疚】（r400，用户 2026-11-24 口径）：它会在 5 场战斗后从牌组自己消失
    //   ⇒ 删除时排到 打击/防御 之后（否则等于白烧一次删除机会），但仍在「其余」之前。
    //   其它场景（消耗/弃牌/复制/变化）与普通诅咒完全同档。
    // ---------------------------------------------------------------

    [Test]
    public void Remove_愧疚排在打击防御之后_但仍在其余之前()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),     // Other
            K("GUILTY", CUR),            // SelfRemovingCurse
            K("CURSE_OF_THE_BELL", CUR), // Curse（普通诅咒仍最优先）
            K("DEFEND_SILENT", SKL),     // BasicDefend
            K("STRIKE_IRONCLAD", ATK),   // BasicStrike
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Remove, kinds);
        Assert.That(ranked, Is.EqualTo(new[] { 2, 4, 3, 1, 0 }),
            "普通诅咒 > 打击 > 防御 > 【愧疚】 > 其余");
        Assert.That(ranked.IndexOf(1), Is.GreaterThan(ranked.IndexOf(3)), "【愧疚】不能排在基础防御之前");
    }

    [Test]
    public void Remove_只有愧疚时仍会删它()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("FLAME_BARRIER", SKL),
            K("GUILTY", CUR),
        };

        List<int> ranked = WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Remove, kinds);
        Assert.That(ranked[0], Is.EqualTo(1), "没别的坏牌时该删的还是要删（不能什么都不删）");
    }

    [Test]
    public void 愧疚在消耗与弃牌场景与普通诅咒同档()
    {
        List<WakuuCardKind> kinds = new()
        {
            K("STRIKE_IRONCLAD", ATK),
            K("GUILTY", CUR),
            K("BURN", STA),
        };

        Assert.That(
            WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Exhaust, kinds),
            Is.EqualTo(new[] { 1, 2, 0 }),
            "消耗：愧疚与诅咒同档，仍排在状态与打击之前");

        Assert.That(
            WakuuPriorityPicking.RankIndicesByScenario(WakuuPickScenario.Discard, kinds),
            Is.EqualTo(new[] { 1, 2, 0 }),
            "弃牌：同上");
    }

    [Test]
    public void Sly_在其他场景的默认语义()
    {
        WakuuCardKind sly = WakuuPriorityPicking.ClassifyCard("SLY_KNIFE", ATK, isSly: true);

        // Remove：奇巧是正面牌，不优先消耗（权重同 Other，排在坏牌之后）
        List<int> remove = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Remove, new List<WakuuCardKind> { K("CURSE_OF_THE_BELL", CUR), sly });
        Assert.That(remove[0], Is.EqualTo(0), "Remove 场景诅咒应优先于奇巧");

        // Copy：奇巧算好牌，可优先复制
        List<int> copy = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Copy, new List<WakuuCardKind> { K("STRIKE_IRONCLAD", ATK), sly });
        Assert.That(copy[0], Is.EqualTo(1), "Copy 场景奇巧应优先于打击");

        // Transform：奇巧硬排除（变掉会失去白嫖机制）
        List<int> transform = WakuuPriorityPicking.RankIndicesByScenario(
            WakuuPickScenario.Transform, new List<WakuuCardKind> { K("STRIKE_IRONCLAD", ATK), sly });
        Assert.That(transform[0], Is.EqualTo(0), "Transform 场景打击应优先于奇巧");
    }
}

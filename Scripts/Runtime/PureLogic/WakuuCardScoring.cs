using System;
using System.Collections.Generic;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>评分用的卡牌类型（纯逻辑镜像，避免 PureLogic 依赖游戏模型）。</summary>
internal enum WakuuScoreCardKind
{
    /// <summary>无类型/状态/诅咒/任务等。</summary>
    Other,

    Attack,
    Skill,
    Power,
}

/// <summary>评分关注的关键词（只取影响出牌优先级的三个，§18.2.4）。</summary>
[Flags]
internal enum WakuuScoreKeywords
{
    None = 0,

    /// <summary>消耗：用后永久移除，谨慎打（-5）。</summary>
    Exhaust = 1,

    /// <summary>虚无：不打就消失，倾向打出（+10）。</summary>
    Ethereal = 2,

    /// <summary>保留：可以留到更好的时机（-8）。</summary>
    Retain = 4,
}

/// <summary>评分用的卡牌稀有度（纯逻辑镜像，避免 PureLogic 依赖游戏模型）。</summary>
internal enum WakuuScoreRarity
{
    /// <summary>未识别（默认：不加不减，保持旧行为）。</summary>
    Unknown = 0,

    /// <summary>基础牌（打击 / 防御）：卡组填充物，同等效果下应让位给更强的牌。</summary>
    Basic,

    Common,
    Uncommon,
    Rare,

    /// <summary>其它（先古 / 事件 / 衍生 / 状态等）：不参与基础牌惩罚。</summary>
    Other,
}

/// <summary>评分关注的指向类型（只区分会改变评分口径的几种）。</summary>
internal enum WakuuScoreTargetKind
{
    None,
    Self,
    AnyEnemy,
    AllEnemies,
    AnyPlayer,
    AnyAlly,
    AllAllies,

    /// <summary>其它/未知（含 RandomEnemy / TargetedNoCreature / Osty 等）。</summary>
    Other,
}

/// <summary>
/// 单张牌的评分输入（纯数据，不依赖游戏类型，可直接单测）。
/// 运行时由 <c>ScoredWakuuBrain</c> 从 <c>CardModel</c> 映射而来。
/// </summary>
internal readonly struct WakuuScoreInput
{
    public WakuuScoreInput(
        WakuuScoreCardKind kind,
        int cost,
        bool isXCost,
        bool gainsBlock,
        WakuuScoreKeywords keywords,
        WakuuScoreTargetKind targetKind,
        int estimatedDamage,
        int estimatedBlock,
        WakuuScoreRarity rarity = WakuuScoreRarity.Unknown,
        bool hasNonDamageEffect = false,
        bool hasKillBonus = false,
        bool hasImpaleBonus = false,
        int hitCount = 1)
    {
        Kind = kind;
        Cost = cost;
        IsXCost = isXCost;
        GainsBlock = gainsBlock;
        Keywords = keywords;
        TargetKind = targetKind;
        EstimatedDamage = estimatedDamage;
        EstimatedBlock = estimatedBlock;
        Rarity = rarity;
        HasNonDamageEffect = hasNonDamageEffect;
        HasKillBonus = hasKillBonus;
        HasImpaleBonus = hasImpaleBonus;
        HitCount = hitCount;
    }

    public WakuuScoreCardKind Kind { get; }

    /// <summary>本次要花掉的能量（X 费牌 = 当前能量，与游戏 <c>GetAmountToSpend()</c> 同口径）。</summary>
    public int Cost { get; }

    /// <summary>X 费牌（费用随能量浮动，评分与排序都单独处理）。</summary>
    public bool IsXCost { get; }

    /// <summary>是否提供格挡（游戏 <c>CardModel.GainsBlock</c>）。</summary>
    public bool GainsBlock { get; }

    public WakuuScoreKeywords Keywords { get; }

    public WakuuScoreTargetKind TargetKind { get; }

    /// <summary>对单个目标的粗估伤害（含力量、含多段；不含易伤/虚弱等 Hook 修正）。</summary>
    public int EstimatedDamage { get; }

    /// <summary>粗估格挡（含敏捷；不含其它 Hook 修正）。</summary>
    public int EstimatedBlock { get; }

    /// <summary>
    /// 卡牌稀有度（2026-11-30 实机后加入）：基础牌（打击/防御）是同效果下最差的一档，
    /// 不能再靠"最左兜底"压过武装这类更强的牌。
    /// </summary>
    public WakuuScoreRarity Rarity { get; }

    /// <summary>
    /// 攻击牌是否带**伤害以外的效果**（抽牌 / 上易伤虚弱 / 加格挡 / 加资源…）。
    /// 只用于"敌方免疫伤害"时的降分档位（r423）：纯伤害攻击几乎清零，带特效的攻击只降一部分。
    /// </summary>
    public bool HasNonDamageEffect { get; }

    /// <summary>
    /// 这张牌斩杀敌人时有额外收益（狂宴 +最大生命 / 狩猎 +卡牌奖励 / 贪婪之手 +金币，
    /// 以及卡面文本带"斩杀"的第三方牌）。只在"能斩杀非爪牙敌人"时加一次高分（2026-12-01 用户口径）。
    /// </summary>
    public bool HasKillBonus { get; }

    /// <summary>
    /// 这张牌打**被扎穿的敌人**时有额外收益（BowSmack / KiHop / Nail / Recall / Uproot / Wrest /
    /// EpicRetrieval / WahHammer）。只在"场上有本席位自己的箭扎着的敌人"时加分（2026-12-02 用户口径 B）。
    /// </summary>
    public bool HasImpaleBonus { get; }

    /// <summary>
    /// 段数（原版 `Repeat`；没有该变量 = 1）。只用于"有活力时优先多段攻击"的估值
    /// （2026-12-06 用户口径：活力在每一段命中上都加一次）。
    /// </summary>
    public int HitCount { get; }
}

/// <summary>战场态势（评分用的标量快照，全部由 <c>ScoredWakuuBrain</c> 现算）。</summary>
internal readonly struct WakuuScoreSituation
{
    public WakuuScoreSituation(
        int playerHp,
        int playerMaxHp,
        int energy,
        int turnNumber,
        int enemyCount,
        int weakestEnemyEffectiveHp,
        bool lethalDanger,
        bool allEnemiesIntangible = false,
        bool allEnemiesDamageImmune = false,
        bool blockAmplified = false,
        int killBonusTargetEffectiveHp = -1,
        int impaledByOwnerEnemyCount = 0,
        int vigorAmount = 0,
        bool penNibPrimed = false)
    {
        PlayerHp = playerHp;
        PlayerMaxHp = playerMaxHp;
        Energy = energy;
        TurnNumber = turnNumber;
        EnemyCount = enemyCount;
        WeakestEnemyEffectiveHp = weakestEnemyEffectiveHp;
        LethalDanger = lethalDanger;
        AllEnemiesIntangible = allEnemiesIntangible;
        AllEnemiesDamageImmune = allEnemiesDamageImmune;
        BlockAmplified = blockAmplified;
        KillBonusTargetEffectiveHp = killBonusTargetEffectiveHp;
        ImpaledByOwnerEnemyCount = impaledByOwnerEnemyCount;
        VigorAmount = vigorAmount;
        PenNibPrimed = penNibPrimed;
    }

    public int PlayerHp { get; }

    public int PlayerMaxHp { get; }

    public int Energy { get; }

    /// <summary>当前回合数（1 起）。</summary>
    public int TurnNumber { get; }

    /// <summary>可打击的敌人数量。</summary>
    public int EnemyCount { get; }

    /// <summary>最"好杀"的敌人的有效血量（= 当前血 - 格挡）；无敌人时 -1。</summary>
    public int WeakestEnemyEffectiveHp { get; }

    /// <summary>
    /// 致死线：本回合不格挡就会被打死（粗估来袭伤害 ≥ 当前血 + 格挡）。
    /// 由 <c>LocalWakuuThreatEstimate</c> 的意图求和给出；估不到伤害时恒 false（保守，不乱加防御分）。
    /// </summary>
    public bool LethalDanger { get; }

    /// <summary>
    /// 所有可打击敌人都处于"打上去白打"状态：无实体（伤害压成 1）或无限血/护壳耗尽（本回合 0 伤害）。
    /// 攻击牌这时几乎只值 1 点，应当优先格挡 / 铺能力 / 抽牌（2026-11-10 用户口径 + r421 扩展）。
    /// </summary>
    public bool AllEnemiesIntangible { get; }

    /// <summary>
    /// 所有可打击敌人都**免疫伤害**（无限血 / 护壳耗尽，本回合打上去恒为 0）——
    /// 与 <see cref="AllEnemiesIntangible"/> 的区别：无实体还能 1 点/段补刀，这里是真的 0，
    /// 所以攻击牌应当**一张都不打**（r421，2026-11-30 实机：打瀑布巨人 / 硬化外壳为 0 的精英）。
    /// </summary>
    public bool AllEnemiesDamageImmune { get; }

    /// <summary>
    /// 此刻打格挡牌会被翻倍（佩尔的士兵非休眠 / 护腕 / 【不动】 / 影子融合）。
    /// 用户口径 2026-12-01：翻倍时应当优先选"格挡更多"的那张，别把翻倍浪费在小格挡上。
    /// </summary>
    public bool BlockAmplified { get; }

    /// <summary>
    /// 最薄血的**非爪牙**（主敌人）有效血量；没有这样的敌人时 -1。
    /// 只有"斩杀它"时才给带斩杀收益的牌加分 —— 爪牙（小兵）本来就会跟着主敌人死，不值得为它留牌。
    /// </summary>
    public int KillBonusTargetEffectiveHp { get; }

    /// <summary>
    /// 场上"被**本席位自己的**箭扎穿"的敌人数量（2026-12-02 用户口径 B）。
    /// 大于 0 时，吃扎穿的牌（BowSmack / Recall / EpicRetrieval …）才加分 ——
    /// 别的席位扎的箭拔不回来、也不触发本席位的追加效果，所以不算。
    /// </summary>
    public int ImpaledByOwnerEnemyCount { get; }

    /// <summary>
    /// 身上【活力】的层数（0 = 没有）。活力在**每一段命中**上都加一次 ⇒ 多段攻击能把一份活力吃成 N 份
    /// （2026-12-06 用户口径：有活力时尽量先打多段攻击）。
    /// </summary>
    public int VigorAmount { get; }

    /// <summary>
    /// 【钢笔尖】已蓄满（下一张攻击牌 ×2，2026-12-06 用户口径）：此时应当把这一下交给**伤害最高**的攻击牌，
    /// 致死线 / 补刀判断也按翻倍后的伤害算。
    /// </summary>
    public bool PenNibPrimed { get; }
}

/// <summary>
/// 卡牌评分纯函数（可行性分析 §18.2.4「阶段 B：卡牌评分函数」，用户 2026-09-20 拍板实现）。
///
/// 设计取舍（每条都来自可行性分析，不是临场发明）：
/// 1. **§21.4.2 #7 的已知缺陷**：这份评分是**线性总分**，而参考实现明确拒绝线性总分
///    （它把"中间排序"与"终局排序"分离）。当前量级可接受，但**致死线必须前置为硬门槛**，
///    所以本文件的入口是 <see cref="PickBestIndex"/> ——「先筛救命牌、再比分数」，
///    而不是让救命牌去和攻击牌比总分。
/// 2. **§18.2.7 X 费收尾**：X 费牌的效果随能量放大，应当**最后打**；
///    只要还有非 X 费可打牌，就不选 X 费（<see cref="PickBestIndex"/> 里的两级筛选）。
/// 3. **同分保留最左**：与既有「最左兜底」语义一致（<c>HeuristicWakuuBrain</c> 取手牌最左可打牌），
///    让"评分无差别"时行为可预期、可回归。
/// 4. **分数下限 0**：负分一律截断到 0，避免"惩罚项把牌压成负数"后在并列比较里出现反直觉结果。
/// </summary>
internal static class WakuuCardScoring
{
    /// <summary>危险血线：当前血量低于上限一半时视为需要防御（§18.2.4）。</summary>
    private const int DangerHpNumerator = 1;

    private const int DangerHpDenominator = 2;

    /// <summary>格挡量加分上限（§18.2.4：格挡越高分越高，封顶 20）。</summary>
    private const int MaxBlockBonus = 20;

    /// <summary>
    /// 基础牌（打击 / 防御）惩罚：它们只是卡组填充物，同等效果下必须让位给更强的牌。
    /// 2026-11-30 实机：武装（1 费技能，5 格挡 + 升级一张牌）与防御同为 40 分 ⇒ 并列按最左
    /// 每回合先打防御；打击同样会压过 2 费的特效攻击（65 vs 60）。
    /// </summary>
    private const int BasicCardPenalty = 20;

    /// <summary>攻击牌按粗估伤害加权的上限（避免无限血/巨额伤害牌把线性总分撑爆）。</summary>
    private const int MaxDamageBonus = 15;

    /// <summary>
    /// 敌方全部免疫伤害时：**纯伤害攻击**的惩罚（r423）。基础 30 + 费用 15 = 45，扣 80 后必落到 0，
    /// 只要手上有任何别的牌就不会再选它。
    /// </summary>
    private const int ImmunePureDamageAttackPenalty = 80;

    /// <summary>
    /// 敌方全部免疫伤害时：**带特效攻击**的惩罚（r423）。只扣 10 —— 伤害部分已经不算了（见 Score 里的
    /// 伤害加成），抽牌/上状态/格挡这些效果仍然有效，所以它应当还能和技能牌竞争。
    /// </summary>
    private const int ImmuneEffectAttackPenalty = 10;

    /// <summary>
    /// 格挡翻倍生效时给格挡牌的额外加分上限（2026-12-01 用户口径）。与"缺防御时的格挡加分"叠加：
    /// 翻倍时每一份格挡都值两倍，所以 30 格挡的牌必须压过 5 格挡的防御。
    /// </summary>
    private const int AmplifiedBlockBonus = 20;

    /// <summary>
    /// 能斩杀非爪牙敌人时，带"斩杀收益"的牌（狂宴 / 狩猎 / 贪婪之手）的加分（2026-12-01 用户口径）。
    /// 60 分足够压过 AOE / 补刀加成，但仍在"致死线只选格挡牌"的硬门槛之下（那一步在 PickBestIndex）。
    /// </summary>
    private const int KillBonusModifier = 60;

    /// <summary>
    /// 场上存在"被本席位箭扎穿"的敌人时，吃扎穿的牌的加分（2026-12-02 用户口径 B）。
    /// 25 分只用来"同一档里往前挪"：既压不过致死线的硬门槛，也压不过"能斩杀"（+40 与 +60），
    /// 与用户口径「能斩杀 &gt; 扎穿」一致（确认口径在 TODO §候选加法 B）。
    /// </summary>
    private const int ImpaleBonusModifier = 25;

    /// <summary>群攻牌的基础加分（2026-12-06 用户口径：群怪时群攻要压过单体牌）。</summary>
    private const int AoEBaseBonus = 15;

    /// <summary>群攻牌每多一个敌人的加分。</summary>
    private const int AoEPerExtraEnemyBonus = 5;

    /// <summary>群攻牌"额外目标伤害"的加分上限（避免高伤群攻把线性总分撑爆）。</summary>
    private const int AoEExtraTargetDamageCap = 15;

    /// <summary>
    /// 钢笔尖蓄满时给攻击牌的加分上限（2026-12-06 用户口径：这一下尽量交给伤害最高的攻击牌）。
    /// 与"伤害加成"分开算 —— 那个 15 分封顶，翻倍后的高伤牌会被拉平，这里按翻倍后的伤害再补一档。
    /// </summary>
    private const int PenNibDamageBonusCap = 20;

    /// <summary>
    /// 有活力时"多段攻击"的加分上限（2026-12-06 用户口径）：每多一段就多吃一份活力，
    /// 取 `活力 × (段数-1)`，封顶 15（避免多段牌在活力叠加下无限膨胀）。
    /// </summary>
    private const int VigorMultiHitBonusCap = 15;

    /// <summary>单张牌的总分（0-100+，见类注释的取舍说明）。</summary>
    public static int Score(WakuuScoreInput card, WakuuScoreSituation situation)
    {
        int score = card.Kind switch
        {
            WakuuScoreCardKind.Power => 50,
            WakuuScoreCardKind.Attack => 30,
            WakuuScoreCardKind.Skill => 35,
            _ => 10,
        };

        if (card.IsXCost)
        {
            // X 费：能量越多越值（排序上已在 PickBestIndex 里压到最后，这里只区分"值不值得再囤"）。
            score += Math.Min(Math.Max(situation.Energy, 0), 5) * 4;
        }
        else if (card.Cost == 0)
        {
            score += 15;
        }
        else if (card.Cost <= 1)
        {
            score += 5;
        }

        // 攻击牌按"实际能打多少"加权：让 2 费 12 点的特效攻击压过 1 费 6 点的打击
        // （旧版只看类型与费用，Strike 65 / 2 费攻击 60 ⇒ 永远先打打击）。
        // r423：敌方全部免疫伤害时伤害实际为 0，这项不再给分。
        if (card.Kind == WakuuScoreCardKind.Attack && !situation.AllEnemiesDamageImmune)
        {
            score += Math.Min(Math.Max(card.EstimatedDamage, 0), MaxDamageBonus);
        }

        // 基础牌降档：打击/防御是填充物，同效果时排在所有非基础牌之后。
        if (card.Rarity == WakuuScoreRarity.Basic)
        {
            score -= BasicCardPenalty;
        }

        score += ContextModifier(card, situation);

        if ((card.Keywords & WakuuScoreKeywords.Exhaust) != 0)
        {
            score -= 5;
        }

        if ((card.Keywords & WakuuScoreKeywords.Ethereal) != 0)
        {
            score += 10;
        }

        if ((card.Keywords & WakuuScoreKeywords.Retain) != 0)
        {
            score -= 8;
        }

        return Math.Max(score, 0);
    }

    /// <summary>
    /// 是否需要防御（§18.2.4）：致死线，或当前血量低于上限一半。
    /// 抽出来给大脑判"免疫伤害时要不要保留带格挡的攻击牌"（如铁斩波：0 伤害但 5 格挡）。
    /// </summary>
    internal static bool NeedsDefense(WakuuScoreSituation situation)
    {
        return situation.LethalDanger
            || (situation.PlayerMaxHp > 0
                && situation.PlayerHp * DangerHpDenominator < situation.PlayerMaxHp * DangerHpNumerator);
    }

    /// <summary>
    /// 场景修正（§18.2.4，核心智能所在）。判据全部来自 <see cref="WakuuScoreSituation"/> 的标量快照。
    /// </summary>
    private static int ContextModifier(WakuuScoreInput card, WakuuScoreSituation situation)
    {
        int mod = 0;

        // 防御优先：致死线或血量危险时，格挡牌大幅加分。
        bool needsDefense = NeedsDefense(situation);
        if (needsDefense && card.GainsBlock)
        {
            mod += 30;
            mod += Math.Min(Math.Max(card.EstimatedBlock, 0), MaxBlockBonus);
        }

        // 攻击优先：有可击杀窗口时。
        // 无实体（Intangible）例外：敌方受到的伤害被压成 1，攻击牌不构成"输出窗口"，
        // 只保留"这一下能补刀"的价值，其余一律让位给格挡/能力/抽牌。
        bool killWindow = situation.WeakestEnemyEffectiveHp >= 0;
        if (killWindow && card.Kind == WakuuScoreCardKind.Attack)
        {
            if (situation.AllEnemiesIntangible)
            {
                if (card.EstimatedDamage >= situation.WeakestEnemyEffectiveHp)
                {
                    mod += 40; // 补刀：1 点也能收掉残血敌人
                }
            }
            else
            {
                mod += 20;
                if (card.EstimatedDamage >= situation.WeakestEnemyEffectiveHp)
                {
                    mod += 40; // 能击杀：消除一个威胁源，最高优先级（非致死线时）
                }
            }
        }

        if (situation.AllEnemiesDamageImmune && card.Kind == WakuuScoreCardKind.Attack)
        {
            // r423（用户口径 2026-11-30）：伤害归零，但**效果照常结算**（抽牌 / 上易伤虚弱 / 加格挡…）。
            // 所以纯伤害攻击压到几乎不可能被选（打出去 0 伤害 0 效果），带特效的只降一部分、照常打。
            mod -= card.HasNonDamageEffect ? ImmuneEffectAttackPenalty : ImmunePureDamageAttackPenalty;
        }
        else if (situation.AllEnemiesIntangible && card.Kind == WakuuScoreCardKind.Attack)
        {
            mod -= 25; // 无实体（伤害压成 1/段）：把基础分压到不如技能牌，但仍保留 1 点补刀价值
        }

        // 格挡翻倍（佩尔的士兵 / 护腕 / 不动 / 影子融合）：每一份格挡都值两倍 ⇒
        // 即使当前不缺防御，也要按格挡量排序，别把翻倍浪费在 5 点的防御上。
        if (situation.BlockAmplified && card.GainsBlock)
        {
            mod += 10 + Math.Min(Math.Max(card.EstimatedBlock, 0), AmplifiedBlockBonus);
        }

        // 斩杀收益牌：能斩杀**非爪牙**敌人时优先把这一下交给它（狂宴 +最大生命 / 狩猎 +卡牌奖励 /
        // 贪婪之手 +金币）。爪牙会跟着主敌人一起死，不值得为它交掉斩杀牌。
        // 2026-12-05（用户口径 D）：反过来"斩不掉就留"在候选集那一层落地
        // （`WakuuCardValue.ShouldHoldKillBonusCard`），这里只保留"能斩 ⇒ 加分"这一半。
        if (card.HasKillBonus
            && card.Kind == WakuuScoreCardKind.Attack
            && WakuuKillBonusHoldPolicy.CanKill(card.EstimatedDamage, situation.KillBonusTargetEffectiveHp))
        {
            mod += KillBonusModifier;
        }

        // 吃扎穿的牌（2026-12-02 用户口径 B）：场上有本席位的箭扎着的敌人时优先打，
        // 把"拔箭回收 / 追加效果 / 加倍伤害"这一份白给的价值拿回来。
        // ⚠ 与"能斩杀"的先后按用户建议：能斩杀 > 扎穿（斩杀那档 +40/+60，这里只有 25）。
        if (card.HasImpaleBonus && situation.ImpaledByOwnerEnemyCount > 0)
        {
            mod += ImpaleBonusModifier;
        }

        // 第一回合：能力牌额外加分（早铺永久增益）。
        if (situation.TurnNumber <= 1 && card.Kind == WakuuScoreCardKind.Power)
        {
            mod += 20;
        }

        // 钢笔尖蓄满（2026-12-06 用户口径）：这一下尽量交给**伤害最高**的攻击牌（伤害已按 ×2 估）。
        // 单独一档、按伤害量给分：`伤害加成` 那一项封顶 15，会把翻倍后的高伤牌拉平。
        if (situation.PenNibPrimed
            && card.Kind == WakuuScoreCardKind.Attack
            && !situation.AllEnemiesDamageImmune)
        {
            mod += Math.Min(Math.Max(card.EstimatedDamage, 0), PenNibDamageBonusCap);
        }

        // 活力（2026-12-06 用户口径）：活力在每一段命中上都加一次 ⇒ 有活力时优先多段攻击。
        // 段数来自 `Repeat`（`EstimatedDamage` 里已经按段数算过总伤害，这里再补"多段吃多份活力"的排序分）。
        if (situation.VigorAmount > 0
            && card.Kind == WakuuScoreCardKind.Attack
            && card.HitCount > 1
            && !situation.AllEnemiesDamageImmune)
        {
            mod += Math.Min(situation.VigorAmount * (card.HitCount - 1), VigorMultiHitBonusCap);
        }

        // AoE 价值：多敌人时全体伤害牌加分。
        // 2026-12-06 用户口径：**群怪时群攻牌的分数应当高于单体牌** —— 只按"每多一个敌人 +5"不够，
        // 因为单体牌还有 +10 集火 / +40 斩杀，群攻经常被挤下去；这里把"额外目标吃到的伤害"也算进价值
        // （`EstimatedDamage × (敌人数-1)`，封顶 15）。能斩杀时单体仍应当赢（斩杀 +40 更高）。
        if (situation.EnemyCount >= 2 && card.TargetKind == WakuuScoreTargetKind.AllEnemies)
        {
            int extraTargetDamage = Math.Max(0, card.EstimatedDamage) * (situation.EnemyCount - 1);
            mod += AoEBaseBonus
                + (situation.EnemyCount - 2) * AoEPerExtraEnemyBonus
                + Math.Min(extraTargetDamage, AoEExtraTargetDamageCap);
        }

        // 集火价值：单体攻击牌且当前有击杀窗口。
        if (killWindow && card.TargetKind == WakuuScoreTargetKind.AnyEnemy)
        {
            mod += 10;
        }

        // 能量富余时倾向打贵牌（把能量变成价值）。
        if (situation.Energy >= 4 && card.Cost >= 3)
        {
            mod += 10;
        }

        return mod;
    }

    /// <summary>
    /// 从若干可打牌里挑出**该打的那一张**（返回下标；无候选返回 -1）。规则：
    /// ① 致死线且手上有格挡牌 → 只在格挡牌里选（硬门槛，§21.4.2 #4）；
    /// ② 还有非 X 费可打牌 → 不选 X 费（X 值攒到最后，§18.2.7）；
    ///    **例外（2026-12-06 用户口径）**：敌人数 ≥ 2 时，群攻 X 费牌照常参与比选（否则永远轮不到它）。
    /// ③ 同分保留最左（与既有"最左兜底"一致）。
    /// 两级筛选都会在"筛空了"时逐级放宽，保证任何手牌都能给出候选（绝不返回 -1 而手上有牌）。
    /// </summary>
    public static int PickBestIndex(IReadOnlyList<WakuuScoreInput> cards, WakuuScoreSituation situation)
    {
        if (cards == null || cards.Count == 0)
        {
            return -1;
        }

        bool lethalGate = situation.LethalDanger && HasAny(cards, static card => card.GainsBlock);
        bool preferNonX = HasAny(cards, static card => !card.IsXCost);

        // 2026-12-06 实机（r454 日志 `瓦库群攻未选: 群攻=[WHIRLWIND:107], 选中=[INFERNO:75]`）：
        // X 费群攻的分数明明更高，却被"X 费最后打"整条挡掉 ⇒ 群怪时永远轮不到它。
        // 口径：X 费仍然最后打，但**群怪（敌人数 ≥ 2）时的群攻 X 费牌**参与正常比选。
        bool allowGroupXAoE = situation.EnemyCount >= 2;

        int best = SelectBest(cards, situation, requireBlock: lethalGate, excludeX: preferNonX, allowGroupXAoE: allowGroupXAoE);
        if (best < 0 && preferNonX)
        {
            // 放宽一级：允许 X 费（但仍守致死门槛）。
            best = SelectBest(cards, situation, requireBlock: lethalGate, excludeX: false, allowGroupXAoE: true);
        }

        if (best < 0 && lethalGate)
        {
            // 再放宽：连格挡牌都没有（理论上不会发生，因为 lethalGate 已确认有格挡牌）。
            best = SelectBest(cards, situation, requireBlock: false, excludeX: false, allowGroupXAoE: true);
        }

        // 最后兜底：保持"最左"语义。
        return best < 0 ? 0 : best;
    }

    private static int SelectBest(
        IReadOnlyList<WakuuScoreInput> cards,
        WakuuScoreSituation situation,
        bool requireBlock,
        bool excludeX,
        bool allowGroupXAoE)
    {
        int best = -1;
        int bestScore = int.MinValue;
        for (int i = 0; i < cards.Count; i++)
        {
            WakuuScoreInput card = cards[i];
            if (requireBlock && !card.GainsBlock)
            {
                continue;
            }

            if (excludeX && card.IsXCost && !(allowGroupXAoE && card.TargetKind == WakuuScoreTargetKind.AllEnemies))
            {
                continue;
            }

            int score = Score(card, situation);
            if (score > bestScore)
            {
                // 严格大于 ⇒ 同分保留更靠前的那张（最左兜底）
                bestScore = score;
                best = i;
            }
        }

        return best;
    }

    private static bool HasAny(IReadOnlyList<WakuuScoreInput> cards, Func<WakuuScoreInput, bool> predicate)
    {
        for (int i = 0; i < cards.Count; i++)
        {
            if (predicate(cards[i]))
            {
                return true;
            }
        }

        return false;
    }
}

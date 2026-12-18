#nullable enable

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「条件不满足 = 打出去白费」与「华丽收场优先 / 队友斩杀牌留血」的**纯逻辑**判据
/// （2026-12-18 用户登记的瓦库托管出牌三条候选加法，TODO §候选加法 2026-12-18）。
///
/// 分工：本文件只放可在单测里直接跑的纯函数；游戏信号读取（历史 / 牌堆 / 手牌 / 敌人状态 / 卡面
/// CalculatedVar 求值）在 <see cref="WakuuConditionalPlay"/>，由候选集过滤
/// （<c>ResolveAutoplayHand</c>）与收口判据（<c>HasHostedPlayableCards</c>）**共用同一份口径**
/// —— 违反就是 r422 那种"大脑不出牌 / 收口说还有牌"的死锁。
///
/// <para><b>① 华丽收场优先</b>：【华丽收场】`IsPlayable` = 抽牌堆为空。此时如果先打别的牌抽了牌，
/// 抽牌堆会被弃牌堆洗回 ⇒ 之后【华丽收场】就打不出了。所以「手上有可打出的【华丽收场】、且场上有
/// 能正常掉血的敌人（不是无实体、也不是无限血/护壳耗尽的免伤）时」，托管要把【华丽收场】**直接先打**，
/// 不让别的牌抢在它前面。</para>
///
/// <para><b>② 条件不满足就不打</b>：完整清单与各自我方判据（逐张核对 0.114/0.115 反编译源码
/// `Core/Models/Cards/*.cs`，**前提 = 条件不满足时整张牌完全不结算**；只损失一部分效果的牌
/// 如【怨恨】【死亡之门】【邪眼】【直击要害】【拆卸】不在此列，照常打）：
/// <list type="bullet">
/// <item>【被遗忘的仪式】`FORGOTTEN_RITUAL`：本回合尚未消耗过牌（历史 `CardExhaustedEntry`）⇒ 不回能；</item>
/// <item>【咕嘟冒泡】`BUBBLE_BUBBLE`：没有中毒的敌人（`PoisonPower`）⇒ 不上毒；目标必须是中毒敌人；</item>
/// <item>【契约终结】`PACTS_END`：消耗牌堆张数 &lt; 卡面 `Cards` 阈值 ⇒ 不造成伤害；</item>
/// <item>【心神不宁】`RESTLESSNESS`：手牌不止它自己（其它牌 &gt; 0）⇒ 不抽牌不回能；</item>
/// <item>【急躁】`IMPATIENCE`：手上有攻击牌 ⇒ 不抽牌；</item>
/// <item>【审判】`JUDGEMENT`：没有血量 ≤ 卡面 `Threshold` 的敌人 ⇒ 不即死；目标必须是血量达标者；</item>
/// <item>【乐观】`OPTIMISM`：手牌里没有【悲伤】`SADNESS` ⇒ 不消耗也不抽牌；</item>
/// <item>【未掘宝石】`HIDDEN_GEM`：抽牌堆没有可赋予重放的牌（可打 / 非诅咒任务 / 当前重放 &lt; 1）⇒ 无效果；</item>
/// <item>奥斯提牌（`CardTag.OstyAttack` 全部 + `SACRIFICE`）：【奥斯提】不在场（`IsOstyMissing`）⇒ 伤害/格挡全不结算
///   （碎骨 / 取回 / 重压 / 击掌 / 戳击 / 守护者 / 猛晃 / 得力助手 / 牺牲 / 紧追不放 / 响指 / 榨取 /
///   扫荡凝视 / 出击）；</item>
/// <item>激发充能球的牌（`OrbEvokeType != None`：【双重释放】【四重释放】【多重释放】）：没有充能球 ⇒ 激发 0 次；</item>
/// <item>扎穿牌：【钉刺】`NAIL` 目标身上没有任何箭 ⇒ 整张牌不造成伤害；【回收】`RECALL` / 【拔根】`UPROOT` /
///   【角力】`WREST` 目标身上没有**自己的**箭 ⇒ 整张牌无效果；目标必须是满足者；</item>
/// <item>【狠揍】`BEAT_DOWN`：弃牌堆没有可打出的攻击牌 ⇒ 一张也不自动打出；</item>
/// <item>【破灭】`HAVOC` / 【倾泻】`CASCADE`：抽牌堆与弃牌堆都为空 ⇒ 没牌可自动打出（会先洗弃牌堆）；</item>
/// <item>【横祸】`CATASTROPHE`：抽牌堆为空（它不洗弃牌堆）⇒ 一张也不自动打出；</item>
/// <item>手牌选牌类（唯一结算 = 从手牌里选牌）：【下去！】`BEGONE` / 【绽放】`FLORESCENCE` / 【夜魇】`NIGHTMARE` /
///   【变形】`TRANSFIGURE` / 【洁净】`PURITY` / 【卫兵】`GUARDS` 手里没有别的牌可选 ⇒ 无效果；
///   【双持】`DUAL_WIELD` 手里没有可复制的攻击/能力牌 ⇒ 无效果（按住手牌张数算，不记卡名表外的东西）；</item>
/// <item>计算值为 0（读游戏自己的 `CalculatedVar`：`CalculatedHits`＝命中次数为 0 的攻击牌
///   【弹幕齐射】【终结技】【飞镖】【火枪齐射】【月华冲击】【自地底拉出】【辐射】【螺旋钻】【恶魔火焰】；
///   `CalculatedDamage`＝计算伤害为 0 的攻击牌【全身撞击】【心灵震慑】【黄金斧】【时辰已到】；
///   `CalculatedBlock`＝计算格挡为 0 的牌【堆栈】【海市蜃楼】【模仿】【恶魔之盾】【牺牲】；
///   其它无主变量的单 `CalculatedVar` 牌【飞刀陷阱】【稳定节奏】【同步】【伏打】）⇒ 整张牌 0 结算；</item>
/// <item>【时辰已到】`TIMES_UP`（由 CalculatedDamage 覆盖）：目标必须带【灾厄】`DoomPower`；</item>
/// <item>【模仿】`MIMIC`（由 CalculatedBlock 覆盖）：目标盟友必须当前有格挡。</item>
/// </list></para>
///
/// <para><b>③ 给队友的斩杀牌留血</b>：其它玩家（真人 / 瓦库）手牌里有**此刻能打出**、且**能斩杀**某个
/// 非爪牙（主）敌人的斩杀收益牌（【狂宴】/【狩猎】/【贪婪之手】+ 卡面文本兜底）时，本席位托管**不击杀**那只
/// 主敌人（留血——非致命伤害照常，让斩杀收益归到队友那张牌上）。三个边界：
/// ① 非爪牙怪（`IsPrimaryEnemy`）才留，爪牙会跟着主敌人死；
/// ② 自己开场就致死（致死线 `IsLethalDanger`）时不留——先活下来；③ 本席位自己的斩杀收益牌能斩杀时
/// 照打（收益同样归到斩杀牌，不拦自己）；队友已结束回合（`IsPlayerReadyToEndTurn`）或已死不算"能打出"。</para>
///
/// ⚠ 认不出的第三方卡**一律照常打**；所有判据读不到 / 抛异常一律按"不跳过"处理。
/// </summary>
internal static class WakuuConditionalPlayPolicy
{
    /// <summary>【契约终结】：消耗牌堆张数达到卡面阈值才造成伤害。</summary>
    internal static bool PactsEndConditionMet(int exhaustPileCardCount, int requiredCards)
    {
        return requiredCards > 0 && exhaustPileCardCount >= requiredCards;
    }

    /// <summary>【心神不宁】：只有它是手里唯一一张牌时才抽牌回能。</summary>
    internal static bool RestlessnessConditionMet(int otherCardsInHand)
    {
        return otherCardsInHand <= 0;
    }

    /// <summary>【急躁】：手牌里没有攻击牌时才抽牌。</summary>
    internal static bool ImpatienceConditionMet(int attackCardsInHand)
    {
        return attackCardsInHand <= 0;
    }

    /// <summary>【恶魔火焰】：手里至少还有另一张牌可被消耗并计数。</summary>
    internal static bool FiendFireConditionMet(int otherCardsInHand)
    {
        return otherCardsInHand > 0;
    }

    /// <summary>【审判】：目标当前血量不高于阈值才会被即死。</summary>
    internal static bool JudgementTargetEligible(int targetCurrentHp, int threshold)
    {
        return threshold > 0 && targetCurrentHp <= threshold;
    }

    /// <summary>【未掘宝石】：这张抽牌堆里的牌能不能被赋予重放（对应原版 `HiddenGem.OnPlay` 的过滤）。</summary>
    internal static bool HiddenGemCardEligible(bool hasUnplayableKeyword, bool isCurseOrQuest, int enchantedReplayCount)
    {
        return !hasUnplayableKeyword && !isCurseOrQuest && enchantedReplayCount < 1;
    }

    /// <summary>游戏自己的 `CalculatedVar` 求值结果为 0 或负数 ⇒ 这张牌没有数值输出。</summary>
    internal static bool IsZeroCalculated(decimal value)
    {
        return value <= 0m;
    }

    /// <summary>【华丽收场】优先：可打出 + 场上有能正常掉血的敌人时才抢着先打。</summary>
    internal static bool ShouldPrioritizeGrandFinale(bool isGrandFinale, bool canPlay, bool hasHittableDamageableEnemy)
    {
        return isGrandFinale && canPlay && hasHittableDamageableEnemy;
    }

    /// <summary>这只主敌人此刻是否该留给队友的斩杀收益牌（致死线 / 爪牙 / 队友打不出或不致死 ⇒ 不留）。</summary>
    internal static bool EnemyReservedForTeammateKill(
        bool isPrimaryEnemy,
        bool teammateKillCardCanFinishNow,
        bool ownerInLethalDanger)
    {
        return isPrimaryEnemy && teammateKillCardCanFinishNow && !ownerInLethalDanger;
    }

    /// <summary>这一下会不会抢走队友的斩杀收益（打的是保留目标、能打死、且本席位的牌不是斩杀收益牌）。</summary>
    internal static bool WouldStealReservedKill(
        bool cardHasKillBonus,
        bool targetReserved,
        int estimatedDamage,
        int targetEffectiveHp)
    {
        return !cardHasKillBonus && targetReserved && estimatedDamage >= targetEffectiveHp;
    }

    /// <summary>单体目标牌：只要还有至少一个不会抢斩杀的目标就算能安全打；自己的斩杀牌永远放行。</summary>
    internal static bool HasSafeTargetForReservedKill(bool cardHasKillBonus, int safeTargetCount)
    {
        return cardHasKillBonus || safeTargetCount > 0;
    }
}

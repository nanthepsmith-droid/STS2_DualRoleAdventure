using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using LocalMultiControl.Scripts.Runtime.PureLogic;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 瓦库托管（瓦库形态）功能总开关配置。
/// **2026-12-06 起默认值 = 用户当前的 vakuu_autopilot.json**（逐项见静态属性初始值 / <see cref="WakuuConfigData"/>）；
/// 旧版本"默认全关 = 与 v1.35 原版瓦库行为一致"的口径已作废。
/// 配置文件：%APPDATA%\SlayTheSpire2\vakuu_autopilot.json，每次开局（RunManager.Launch）时重新加载。
/// </summary>
internal static class LocalWakuuAutopilotConfig
{
    private const string ConfigFileName = "vakuu_autopilot.json";

    private static readonly object _ioLock = new();

    /// <summary>总开关（2026-12-06 起默认开 = 用户当前配置）：true 时瓦库角色改发【瓦库形态】遗物并启用新托管行为；false 时保持原低语耳环路径。</summary>
    public static bool UseVakuuForm { get; private set; } = true;

    /// <summary>瓦库形态：打光所有手牌（false = 沿用原版每回合最多 13 张的上限）。</summary>
    public static bool PlayAllCards { get; private set; } = true;

    /// <summary>
    /// 全瓦库局「托管打光后自动结束回合」（r370，**默认开**）：
    /// 一桌所有活着的可行动席位都是托管席位时，托管打光手牌并稳定 800ms 后自动替它们结束回合。
    /// 关 = 完全回到旧行为（必须真人点「结束回合」）。
    /// 判据见 <see cref="AllWakuuAutoEndPolicy"/>；有真人席位的局无论开关如何都不抢。
    /// </summary>
    public static bool AllVakuuAutoEndTurn { get; private set; } = true;

    /// <summary>
    /// **小键盘** <c>1</c>~<c>9</c> <c>/</c> <c>*</c> <c>-</c> 切到第 1~12 号本地席位
    /// （2026-11-18 §排期 5，**默认开**）：只在局内、只在本地多角色开启时响应；
    /// 判定见 <see cref="SeatHotkeyPolicy"/>，关掉即回到"只有 Tab 循环切人"。
    /// ⚠ 大键盘 <c>1</c>~<c>0</c> 是原版"选第 N 张手牌"，不能拿来切人。
    /// </summary>
    public static bool SeatHotkeySwitch { get; private set; } = true;

    /// <summary>瓦库形态：后台托管——不再为瓦库角色自动切换前台。</summary>
    public static bool BackgroundMode { get; private set; } = true;

    /// <summary>瓦库形态：压制原版低语耳环的自动出牌钩子（保留其 +1 能量）。</summary>
    public static bool SuppressVanillaEarring { get; private set; } = true;

    /// <summary>
    /// 防止瓦库托管遗物被第三方效果移除（r83，默认开）：拦截 Player.RemoveRelicInternal 保住
    /// 【瓦库形态】/【永久低语耳环】，并让托管判据在遗物缺失时按瓦库名单兜底 + 补发。
    /// 关闭 = 回到 r82 行为（遗物可被引擎/第三方正常移除，移除后瓦库停止自动操作）。
    /// </summary>
    public static bool KeepWakuuFormRelic { get; private set; } = true;

    /// <summary>瓦库形态：战后卡牌奖励自动领最左（仅瓦库角色自己的奖励）。</summary>
    public static bool AutoClaimCards { get; private set; } = true;


    /// <summary>
    /// 瓦库抓牌形态档位（用户 2026-11-19 口径，默认中卡组）：<c>small</c> / <c>normal</c> / <c>big</c>。
    /// 判定与阈值见 <see cref="WakuuCardPickPolicy"/>。
    /// </summary>
    public static string CardPickTier { get; private set; } = WakuuCardPickPolicy.NormalTier;

    /// <summary>档位的枚举形态（每帧都会读，干脆在 Apply 里解析好）。</summary>
    public static WakuuCardPickTier CardPickTierValue { get; private set; } = WakuuCardPickTier.Normal;

    /// <summary>瓦库形态：金币与遗物奖励自动领取。</summary>
    public static bool AutoClaimGoldRelics { get; private set; } = true;

    /// <summary>
    /// 瓦库形态：药水奖励自动领取（2026-08-25 追加拍板）。
    /// 有空位直接领；满栏时若栏内有鲜血药水先喝掉腾位；否则奖励稀有度高于栏内最低稀有度
    /// 才丢弃栏内最低者领取，等价或更低则不领。
    /// </summary>
    public static bool AutoClaimPotions { get; private set; } = true;

    /// <summary>瓦库形态：非共享事件自动选最上（复杂/进战斗选项即停，交还真人）。</summary>
    public static bool AutoChooseEvents { get; private set; } = true;

    /// <summary>瓦库形态：火堆自动选择（低血睡觉；高血按策略升级牌或用遗物选项；帐篷多选全拿）。</summary>
    public static bool AutoRestChoice { get; private set; } = true;

    /// <summary>
    /// 瓦库四功能 · 净化（默认开；2026-12-06 起 = 用户当前配置）：休息处给真人席位注入「净化」选项，
    /// 先选一个瓦库、再删其卡组里的牌（每次最多 5 张）。见 <see cref="PurifyWakuuRestSiteOption"/>。
    /// </summary>
    public static bool PurifyWakuu { get; private set; } = true;

    /// <summary>
    /// 瓦库四功能 · 我们联合（默认关）：战斗界面给真人一个「我们联合」按钮（每场战斗一次）——
    /// 双向复制（真人卡组 → 瓦库手牌 / 瓦库卡组 → 真人手牌）。见 <see cref="LocalWakuuUniteRuntime"/>。
    /// </summary>
    public static bool UniteVakuu { get; private set; }

    /// <summary>
    /// 瓦库四功能 · 炼化（默认关）：休息处给真人席位注入「炼化」选项 ——
    /// 先选一个瓦库，再收编它的牌 / 1 件遗物 / 按比例的血量与血上限，最后把它的血量与血上限清零。
    /// 见 <see cref="RefineWakuuRestSiteOption"/>。
    /// </summary>
    public static bool RefineVakuu { get; private set; }

    /// <summary>炼化 · 血量/血上限收编比例档位（all / half / quarter，默认 quarter）。</summary>
    public static string RefineHpRatio { get; private set; } = WakuuRefinePolicy.HpRatioQuarter;

    /// <summary>炼化 · 卡组自选张数上限档位（any / 20 / 5，默认 5）。</summary>
    public static string RefineCardLimit { get; private set; } = WakuuRefinePolicy.CardLimit5;

    /// <summary>炼化 · 遗物自选件数上限档位（any / 5 / 3 / 1，默认 3）。</summary>
    public static string RefineRelicLimit { get; private set; } = WakuuRefinePolicy.RelicLimit3;

    /// <summary>炼化 · 是否收编瓦库的牌与遗物（默认开；关掉 = 只收血量并炼掉，给复活留活路）。</summary>
    public static bool RefineTakeVakuuAssets { get; private set; } = true;

    /// <summary>炼化 · 是否收编瓦库的药水（默认开；拿 1 瓶后移除它全部药水）。</summary>
    public static bool RefineTakeVakuuPotions { get; private set; } = true;

    /// <summary>
    /// 瓦库四功能 · ④「瓦库的爹」（默认开；2026-12-06 起 = 用户当前配置）：开关开时开局给**真人席位**发一件遗物【瓦库的爹】，
    /// 战斗开始时给 3 张占位牌（效果留空）。见 <see cref="WakuuDaddyPolicy"/> / <c>LocalWakuuDaddyRelic</c>。
    /// </summary>
    public static bool VakuuDaddy { get; private set; } = true;

    /// <summary>
    /// 战灵召唤（原 ④「地狱战神」，#21）（默认关）：开局给**真人席位**发遗物【地狱耳环】，
    /// 休息处多出一条【分裂精神】选项（消耗当前血量百分比换 1 个计数）。
    /// 见 <see cref="HellwarSummonRuntime"/> / <see cref="HellwarSplitSpiritOption"/>。
    /// </summary>
    public static bool HellwarGod { get; private set; }

    /// <summary>
    /// 「四权之神」（默认关）：开局给**真人席位**发遗物【四权之神】；被打死时消耗 1 次计数、
    /// 回 20% 生命 + 从心灵腐化/懒惰/衰朽 三选一付代价，本场第一次复活爆出分身（最多 4 个、
    /// 第 1~4 个各带喜/怒/哀/乐一种 buff，瓦库托管）；分身替本体承伤一半。
    /// 见 <see cref="FourElementsCloneFactory"/> / <c>LocalWakuuFourElementsRelic</c>。
    /// </summary>
    public static bool FourElements { get; private set; }

    /// <summary>战灵召唤 · 【分裂精神】扣血档位（10 / 15 / 20，默认 20%，基数 = 当前血量）。</summary>
    public static string HellwarSplitHpRatio { get; private set; } = HellwarSummonPolicy.DefaultSplitHpRatio;

    /// <summary>战灵召唤 · D5 档位（默认 true = 用完【分裂精神】后仍能休息 / 锻造）。</summary>
    public static bool HellwarSplitFree { get; private set; } = true;

    /// <summary>战灵召唤 · 每进入新的一幕自动获得计数（默认开；2026-12-06 起 = 用户当前配置）。</summary>
    public static bool HellwarActGain { get; private set; } = true;

    /// <summary>战灵召唤 · 每幕自动获得计数的档位（1 / 2 / 3，默认 3）。</summary>
    public static string HellwarActGainAmount { get; private set; } = HellwarSummonPolicy.DefaultActGainAmount;

    /// <summary>战灵召唤 · 【无尽战神】允许开出先古档（默认关；2026-10-10 用户追加）。</summary>
    public static bool HellwarEndlessAncient { get; private set; }

    /// <summary>战灵召唤 · 普通档预设卡组文本（空 = 内置默认 = 召唤者自身角色初始卡组；配置里手改）。</summary>
    public static string HellwarDeckCommon { get; private set; } = string.Empty;

    /// <summary>战灵召唤 · 罕见档（静默猎手皮）预设卡组文本（空 = 内置默认）。</summary>
    public static string HellwarDeckRare { get; private set; } = string.Empty;

    /// <summary>战灵召唤 · 稀有档（铁甲战士皮）预设卡组文本（空 = 内置默认）。</summary>
    public static string HellwarDeckEpic { get; private set; } = string.Empty;

    /// <summary>战灵召唤 · 先古档（摄政王皮）预设卡组文本（空 = 内置默认）。</summary>
    public static string HellwarDeckAncient { get; private set; } = string.Empty;

    /// <summary>
    /// 取某档位的**预设卡组配置文本**（空 = 用内置默认）。
    /// 唯一调用点 = <see cref="HellwarWarGodDecks.Resolve"/>（召唤时解析）。
    /// </summary>
    public static string HellwarDeckOverride(HellwarWarGodTier tier)
    {
        return tier switch
        {
            HellwarWarGodTier.Common => HellwarDeckCommon,
            HellwarWarGodTier.Rare => HellwarDeckRare,
            HellwarWarGodTier.Epic => HellwarDeckEpic,
            HellwarWarGodTier.Ancient => HellwarDeckAncient,
            _ => string.Empty,
        };
    }

    /// <summary>休息处选项横向滚动条（默认开；与其它 mod 改动重合时可关）。</summary>
    public static bool RestSiteOptionScroll { get; private set; } = true;

    /// <summary>
    /// 瓦库形态：战斗中自动用药水（Phase 2.5 保守版；2026-12-06 起默认开 = 用户当前配置）。
    /// 血液/再生低血自用；果汁到手立刻喝；增益/攻击/卡牌授予类精英 Boss 战首回合用；
    /// mod 药水普通战斗随机回合消耗；未分类原版药水保守跳过。
    /// </summary>
    public static bool AutoUsePotions { get; private set; } = true;

    /// <summary>涅奥（NEOW）开局奖励是否也自动选（默认关，已拍板 #3）。</summary>
    public static bool NeowAutoChoose { get; private set; }

    /// <summary>
    /// 社区统计辅助（可行性分析 §8.2，默认开；2026-12-06 起 = 用户当前配置）：开启后卡牌奖励与事件选项优先参考
    /// SkadaHelper 的社区统计（卡牌 PickRate + 因果增益、事件选项胜率）；
    /// 未安装、查表 miss、样本量不足一律静默回退到与关闭时完全一致的行为。
    /// </summary>
    public static bool SkadaAssist { get; private set; } = true;

    /// <summary>
    /// 智能选牌优先级（可行性分析 §9.1/9.2，默认开；2026-12-06 起 = 用户当前配置）：开启后事件里的牌库删除/变化选牌
    /// 按数据驱动优先级表选取；关闭或场景未知时维持既有 cardPickMode 策略。
    /// </summary>
    public static bool SmartPick { get; private set; } = true;

    /// <summary>
    /// 附魔智能选牌（默认开）：开启后附魔选牌按 WakuuEnchantRules 规则表挑牌
    /// （来源：原版附魔一览表.md 用户填写）；关闭或该附魔填"维持现状"时维持既有 cardPickMode。
    /// </summary>
    public static bool SmartEnchant { get; private set; } = true;

    /// <summary>
    /// 跨角色卡组（默认关）：每个角色战后奖励追加一组从「其他角色」卡池抽取的 3 选 1 卡牌奖励
    /// （原作者未完成的 v1.30 设计，上游 GuyGinat 69c7d99 实现）。
    /// </summary>
    public static bool ExtraCrossCharacterCardReward { get; private set; }

    /// <summary>
    /// 个人偏好记录器（默认开）：记录真人点选的卡牌奖励/事件选项（三级决策链第①级数据源，
    /// 可行性分析 §8.4.1）。只记真人决策，瓦库自动不记。
    /// </summary>
    public static bool PersonalRecorder { get; private set; } = true;

    /// <summary>
    /// 个人统计决策辅助（默认开；2026-12-06 起 = 用户当前配置）：瓦库选牌/选事件优先参考本机个人统计，样本不足回退社区统计。
    /// </summary>
    public static bool PersonalAssist { get; private set; } = true;

    /// <summary>
    /// 个人统计偏好档位（默认角色优先 = v1 现状，行为零变化）。
    /// characterFirst 角色优先 / volumeFirst 总量优先 / characterOnly 只看角色，
    /// 语义见 WakuuPersonalQuery.DecisionTiers 注释。同时影响瓦库卡牌奖励与事件选项两条决策链。
    /// </summary>
    public static string PersonalTier { get; private set; } = CharacterFirstTier;

    /// <summary>
    /// 商店自动化（Phase 4，默认开；2026-12-06 起 = 用户当前配置）：瓦库商店界面打开时自动买卡（社区统计胜率阈值 + 金币保底）。
    /// </summary>
    public static bool ShopAssist { get; private set; } = true;

    /// <summary>
    /// 商店自动买卡补充项（默认开；2026-12-06 起 = 用户当前配置）：查不到社区统计胜率的卡（多为 mod 卡）也按金币保底买入。
    /// </summary>
    public static bool ShopAssistBuyNoData { get; private set; } = true;

    /// <summary>
    /// 商店自动买遗物（Phase 4 增量，默认开；2026-12-06 起 = 用户当前配置）：遗物无社区评级，只按价格 + 金币保底；
    /// 且需单机冒险模式（遗物效果触发的选牌要能自动作答）。
    /// </summary>
    public static bool ShopAssistBuyRelics { get; private set; } = true;

    /// <summary>商店自动买药水（Phase 4 增量，默认开；2026-12-06 起 = 用户当前配置）：价格 + 金币保底 + 药水栏有空位。</summary>
    public static bool ShopAssistBuyPotions { get; private set; } = true;

    /// <summary>商店自动删牌（Phase 4 增量 v3，默认开；2026-12-06 起 = 用户当前配置）：价格 + 金币保底，Remove 场景优先级挑一张删。</summary>
    public static bool ShopAssistBuyRemoval { get; private set; } = true;

    /// <summary>
    /// 自有统计角标（默认开；2026-12-06 起 = 用户当前配置）：奖励选牌卡/商店卡/事件选项按钮的右下角个人统计角标 + 悬停弹窗。
    /// 只显示本地个人记录器数据，与皮皮军师/SkadaHelper 社区统计 UI 分开。
    /// </summary>
    public static bool StatBadge { get; private set; } = true;

    /// <summary>
    /// 自有统计角标位置档位（默认左下：避开皮皮军师/SkadaHelper 画在卡右侧的社区统计标签）。
    /// </summary>
    public static string StatBadgeCorner { get; private set; } = WakuuStatBadgeCorner.Default;

    /// <summary>
    /// 统计角标数据来源档位（默认仅个人）：personalOnly / personalThenCommunity / blended。
    /// </summary>
    public static string StatBadgeSource { get; private set; } = WakuuStatBadgeSource.Default;

    /// <summary>
    /// 召唤物血量显示（默认开）：本地多控顶部玩家状态条上显示玩家持有的全部召唤物血条。
    /// 只做显示，不改变任何玩法判定（瓦库托管是否用到 Osty 数据另有逻辑）。
    /// </summary>
    public static bool PetHpBadge { get; private set; } = true;

    /// <summary>
    /// 玩家状态角标（QOL-3，默认开）：顶部玩家状态条上显示该玩家的「污染 / 沙坑」层数，
    /// 都按**本人那一份**取值（沙坑是 boss 身上的实例型 power，每个玩家一份）。
    /// 只做显示，不改变任何玩法判定。
    /// </summary>
    public static bool SeatStatusBadge { get; private set; } = true;

    /// <summary>
    /// 前台角色脚下光环（r410，默认开）：纯视觉标记，12 席时一眼看出当前是谁在行动。
    /// 见 <see cref="LocalForegroundAuraUi"/> / <see cref="PartyStatusVisibilityPolicy"/> 同批的视觉项。
    /// </summary>
    public static bool ActiveSeatAura { get; private set; } = true;

    /// <summary>
    /// 角色头顶号位标签（2026-12-07，默认开）：<c>P3</c> / <c>B3</c> 小徽标，当前前台那席金色。
    /// 判据在 <see cref="SeatIndexLabelPolicy"/>，节点在 <see cref="LocalCombatVisualCompanionNode"/>（纯视觉）。
    /// </summary>
    public static bool SeatIndexLabel { get; private set; } = true;

    /// <summary>
    /// 顶部玩家状态条的切人箭头（r417，默认开）：关掉 = 隐藏那些「◀」箭头按钮、恢复显示玩家编号；
    /// 切人仍可用 Tab / 小键盘 / 右键点该行 / 队友面板的「切到这个角色」。
    /// 判据在 <see cref="LocalMultiplayerPlayerStateSwitchUi"/>（只读本开关，纯显示）。
    /// </summary>
    public static bool SwitchArrows { get; private set; } = true;

    /// <summary>
    /// 背景角色血条/格挡条条件常显（r410，默认关；2026-12-06 起 = 用户当前配置）：只显「血量不满 或 格挡 &gt; 0」的席位，满血无格挡照旧隐藏。
    /// 判据在 <see cref="PartyStatusVisibilityPolicy"/>。
    /// </summary>
    public static bool AlwaysShowPartyStatus { get; private set; } = false;

    // r419：「Progress parse」读档校验噪音过滤已**拆成独立的本地 mod**
    // （D:\Download\pain\ProgressParseNoiseFilter\，不进 git / 不发布，PPN_DISABLE=1 关掉）。
    // 配置键 progressParseNoiseFilter 不再读取；旧 json 里的残留键会被忽略。


    /// <summary>
    /// **极速模式（Blitz）商店自动购买**（默认开；2026-12-06 起 = 用户当前配置）：进店即替所有瓦库形态席位按
    /// <see cref="BlitzShopBuyPolicy"/> 买满 3 次机会（条目不花金币，代价是诅咒/牌组改动）。
    /// 判据与优先级见该纯逻辑类；运行层 = <see cref="LocalWakuuBlitzShopAuto"/>。
    /// </summary>
    public static bool BlitzShopAutoBuy { get; private set; } = true;

    /// <summary>
    /// 跳过「其他人」的回合开始抽牌演出（改进-1，默认开；2026-12-06 起 = 用户当前配置）：
    /// 回合开始只保留当前前台玩家的抽牌演出，其余玩家不切前台（其抽牌按原版规则瞬时生效）。
    /// </summary>
    public static bool SkipTurnStartDrawAnim { get; private set; } = true;

    /// <summary>
    /// 瓦库出牌加速（改进-2 / r117，默认关；2026-12-06 起 = 用户当前配置）：瓦库自动出牌时跳过卡牌堆动画与两段固定等待
    /// （<c>CardCmd.AutoPlay(skipCardPileVisuals: true)</c>）。判定见 <see cref="WakuuPlaySpeedPolicy"/>。
    /// </summary>
    public static bool FastWakuuPlay { get; private set; } = false;

    /// <summary>
    /// 瓦库出牌走原生动作队列（改进-2 / 方案 D，**默认开** —— 2026-09-26 由实验档转正）：
    /// 开启后瓦库出牌改用 <c>PlayCardAction</c> 入自己的动作队列（原版"代理玩家出牌"路径），
    /// 语义迁移（isAutoPlay / 目标预解析 / 扣费）与风险见 <see cref="WakuuPlayQueuePolicy"/> 与方案 §12.2。
    /// 路径判定走纯函数 <see cref="WakuuPlayQueuePolicy.DecidePath"/>。
    /// </summary>
    public static bool WakuuPlayQueue { get; private set; }

    /// <summary>
    /// 瓦库并发出牌（改进-2 / 方案 D，**默认开** —— 2026-09-26 由实验档转正，仅 <see cref="WakuuPlayQueue"/> 开时生效）：
    /// 出牌循环不再抢占全局 <c>SelectorScopeGate</c>，多瓦库真正重叠（等选择时不挡别人）。
    /// 判定与前提见 <see cref="WakuuPlayQueuePolicy.IsOverlappingQueuePlay"/> 与方案 §12.11。
    /// </summary>
    public static bool WakuuPlayOverlap { get; private set; }

    /// <summary>
    /// 瓦库托管视角策略（改进-2 / Phase 0，默认 <see cref="WakuuViewModes.Never"/> 不跟随）：
    /// never=不跟随 / keyNodes=仅关键节点（瓦库回合开始）跟随 / always=全程跟随。
    /// 仅当 <see cref="BackgroundMode"/> 开启时生效；后台托管关闭时一律按 always（向后兼容）。
    /// 判定由纯函数 <see cref="WakuuViewPolicy"/> 统一收口。
    /// </summary>
    public static string ViewMode { get; private set; } = WakuuViewModes.Default;

    /// <summary>
    /// 事件自动选择的策略：first=第一个（最上）/ last=最后一个 / random=随机。
    /// 很多事件一直选第一个会死，可切到 last 或 random 规避。
    /// </summary>
    public static string EventChoiceMode { get; private set; } = RandomChoiceMode;

    /// <summary>
    /// 战斗内效果选牌策略（酒狐合成二选一、开局遗物二选一、"从手牌选 N 张"、
    /// 事件中的附魔/升级/变化选牌等）：first=最前 / last=最后 / random=随机 / rare=稀有度最高。
    /// 默认 last，避免合成永远拿到排在最前的牌。卡牌奖励不受此影响（始终领最左）。
    /// </summary>
    public static string CardPickMode { get; private set; } = LastChoiceMode;

    /// <summary>
    /// 战斗决策大脑（任务 2.2，默认评分 scored；2026-12-06 起 = 用户当前配置）：heuristic=现有出牌逻辑原样（行为零变化）；
    /// scored=启发式评分（§18.2 轻量评分 + 目标选择升级，2026-09-20 新增）；
    /// auto=自动探测可用求解器（当前未探测到一律回退启发式，行为与 heuristic 相同）。
    /// </summary>
    public static string BrainMode { get; private set; } = ScoredBrainMode;

    /// <summary>
    /// 联机机器人（Co-op Bots）接管席位的原始配置文本（POC，默认空）。
    /// 解析 / 互斥口径见 <see cref="CoopBotsSeatPlan"/>，运行期接管见 <see cref="CoopBotsSeatRuntime"/>。
    /// </summary>
    public static string CoopBotsSeats { get; private set; } = string.Empty;

    public const string FirstChoiceMode = WakuuChoiceModes.First;
    public const string LastChoiceMode = WakuuChoiceModes.Last;
    public const string RandomChoiceMode = WakuuChoiceModes.Random;
    public const string RareChoiceMode = WakuuChoiceModes.Rare;
    public const string HeuristicBrainMode = WakuuBrainModes.Heuristic;
    public const string ScoredBrainMode = WakuuBrainModes.Scored;
    public const string AutoBrainMode = WakuuBrainModes.Auto;
    public const string CharacterFirstTier = WakuuPersonalQuery.PersonalTierCharacterFirst;
    public const string ViewModeNever = WakuuViewModes.Never;
    public const string ViewModeKeyNodes = WakuuViewModes.KeyNodes;
    public const string ViewModeAlways = WakuuViewModes.Always;
    public const string VolumeFirstTier = WakuuPersonalQuery.PersonalTierVolumeFirst;
    public const string CharacterOnlyTier = WakuuPersonalQuery.PersonalTierCharacterOnly;

    public static string ConfigFilePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SlayTheSpire2",
            ConfigFileName);

    /// <summary>
    /// 设置界面专用：更新单个开关，立即刷新内存生效值并把完整配置写回 json。
    /// key 取值与 json 字段一致（useVakuuForm / playAllCards / backgroundMode / suppressVanillaEarring /
    /// autoClaimCards / autoClaimGoldRelics / autoChooseEvents / neowAutoChoose）。
    /// 返回 false 表示 key 未知或写盘失败（内存值也不会变）。
    /// </summary>
    public static bool TrySetAndSave(string key, bool value)
    {
        lock (_ioLock)
        {
            try
            {
                // 以磁盘上的现有内容为底稿改单键，避免覆盖玩家手改的其他字段。
                WakuuConfigData data = ReadConfigDataOrThrow();
                switch (key)
                {
                    case nameof(WakuuConfigData.useVakuuForm): data.useVakuuForm = value; break;
                    case nameof(WakuuConfigData.playAllCards): data.playAllCards = value; break;
                    case nameof(WakuuConfigData.allVakuuAutoEndTurn): data.allVakuuAutoEndTurn = value; break;
                    case nameof(WakuuConfigData.seatHotkeySwitch): data.seatHotkeySwitch = value; break;
                    case nameof(WakuuConfigData.backgroundMode): data.backgroundMode = value; break;
                    case nameof(WakuuConfigData.suppressVanillaEarring): data.suppressVanillaEarring = value; break;
                    case nameof(WakuuConfigData.keepVakuuFormRelic): data.keepVakuuFormRelic = value; break;
                    case nameof(WakuuConfigData.autoClaimCards): data.autoClaimCards = value; break;
                    case nameof(WakuuConfigData.autoClaimGoldRelics): data.autoClaimGoldRelics = value; break;
                    case nameof(WakuuConfigData.autoClaimPotions): data.autoClaimPotions = value; break;
                    case nameof(WakuuConfigData.autoChooseEvents): data.autoChooseEvents = value; break;
                    case nameof(WakuuConfigData.autoRestChoice): data.autoRestChoice = value; break;
                    case nameof(WakuuConfigData.purifyVakuu): data.purifyVakuu = value; break;
                    case nameof(WakuuConfigData.uniteVakuu): data.uniteVakuu = value; break;
                    case nameof(WakuuConfigData.refineVakuu): data.refineVakuu = value; break;
                    case nameof(WakuuConfigData.refineTakeVakuuAssets): data.refineTakeVakuuAssets = value; break;
                    case nameof(WakuuConfigData.refineTakeVakuuPotions): data.refineTakeVakuuPotions = value; break;
                    case nameof(WakuuConfigData.vakuuDaddy): data.vakuuDaddy = value; break;
                    case nameof(WakuuConfigData.hellwarGod): data.hellwarGod = value; break;
                    case nameof(WakuuConfigData.fourElements): data.fourElements = value; break;
                    case nameof(WakuuConfigData.hellwarSplitFree): data.hellwarSplitFree = value; break;
                    case nameof(WakuuConfigData.hellwarActGain): data.hellwarActGain = value; break;
                    case nameof(WakuuConfigData.hellwarEndlessAncient): data.hellwarEndlessAncient = value; break;
                    case nameof(WakuuConfigData.restSiteOptionScroll): data.restSiteOptionScroll = value; break;
                    case nameof(WakuuConfigData.autoUsePotions): data.autoUsePotions = value; break;
                    case nameof(WakuuConfigData.neowAutoChoose): data.neowAutoChoose = value; break;
                    case nameof(WakuuConfigData.skadaAssist): data.skadaAssist = value; break;
                    case nameof(WakuuConfigData.smartPick): data.smartPick = value; break;
                    case nameof(WakuuConfigData.smartEnchant): data.smartEnchant = value; break;
                    case nameof(WakuuConfigData.extraCrossCharacterCardReward): data.extraCrossCharacterCardReward = value; break;
                    case nameof(WakuuConfigData.personalRecorder): data.personalRecorder = value; break;
                    case nameof(WakuuConfigData.personalAssist): data.personalAssist = value; break;
                    case nameof(WakuuConfigData.shopAssist): data.shopAssist = value; break;
                    case nameof(WakuuConfigData.shopAssistBuyNoData): data.shopAssistBuyNoData = value; break;
                    case nameof(WakuuConfigData.shopAssistBuyRelics): data.shopAssistBuyRelics = value; break;
                    case nameof(WakuuConfigData.shopAssistBuyPotions): data.shopAssistBuyPotions = value; break;
                    case nameof(WakuuConfigData.shopAssistBuyRemoval): data.shopAssistBuyRemoval = value; break;
                    case nameof(WakuuConfigData.statBadge): data.statBadge = value; break;
                    case nameof(WakuuConfigData.petHpBadge): data.petHpBadge = value; break;
                    case nameof(WakuuConfigData.seatStatusBadge): data.seatStatusBadge = value; break;
                    case nameof(WakuuConfigData.activeSeatAura): data.activeSeatAura = value; break;
                    case nameof(WakuuConfigData.seatIndexLabel): data.seatIndexLabel = value; break;
                    case nameof(WakuuConfigData.switchArrows): data.switchArrows = value; break;
                    case nameof(WakuuConfigData.alwaysShowPartyStatus): data.alwaysShowPartyStatus = value; break;
                    case nameof(WakuuConfigData.blitzShopAutoBuy): data.blitzShopAutoBuy = value; break;
                    case nameof(WakuuConfigData.skipTurnStartDrawAnim): data.skipTurnStartDrawAnim = value; break;
                    case nameof(WakuuConfigData.fastVakuuPlay): data.fastVakuuPlay = value; break;
                    case nameof(WakuuConfigData.vakuuPlayQueue): data.vakuuPlayQueue = value; break;
                    case nameof(WakuuConfigData.vakuuPlayOverlap): data.vakuuPlayOverlap = value; break;
                    default:
                        LocalMultiControlLogger.Warn($"瓦库托管配置写入失败：未知开关名 {key}");
                        return false;
                }

                WriteConfigData(data);
                Apply(data, logChanges: true);
                return true;
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn($"瓦库托管配置写入异常（key={key}, value={value}）: {exception.Message}");
                return false;
            }
        }
    }

    /// <summary>
    /// 设置界面专用：更新单个字符串型配置（eventChoiceMode / cardPickMode / vakuuBrain / personalTier /
    /// statBadgeCorner / statBadgeSource / vakuuViewMode）。
    /// 立即刷新内存生效值并写回 json；返回 false 表示 key 未知、值非法或写盘失败。
    /// </summary>
    public static bool TrySetAndSaveString(string key, string value)
    {
        lock (_ioLock)
        {
            try
            {
                if (key is nameof(WakuuConfigData.eventChoiceMode) or nameof(WakuuConfigData.cardPickMode)
                    or nameof(WakuuConfigData.vakuuBrain) or nameof(WakuuConfigData.personalTier)
                    or nameof(WakuuConfigData.statBadgeCorner) or nameof(WakuuConfigData.statBadgeSource)
                    or nameof(WakuuConfigData.vakuuViewMode)
                    or nameof(WakuuConfigData.refineHpRatio) or nameof(WakuuConfigData.refineCardLimit)
                    or nameof(WakuuConfigData.refineRelicLimit)
                    or nameof(WakuuConfigData.hellwarSplitHpRatio)
                    or nameof(WakuuConfigData.hellwarActGainAmount)
                    or nameof(WakuuConfigData.vakuuCardPickTier))
                {
                    string? normalized = key switch
                    {
                        nameof(WakuuConfigData.vakuuCardPickTier) => WakuuCardPickPolicy.NormalizeTier(value),
                        nameof(WakuuConfigData.vakuuBrain) => NormalizeBrainMode(value),
                        nameof(WakuuConfigData.cardPickMode) => NormalizeCardPickMode(value),
                        nameof(WakuuConfigData.personalTier) => NormalizePersonalTier(value),
                        nameof(WakuuConfigData.statBadgeCorner) => WakuuStatBadgeCorner.Normalize(value),
                        nameof(WakuuConfigData.statBadgeSource) => WakuuStatBadgeSource.Normalize(value),
                        nameof(WakuuConfigData.vakuuViewMode) => WakuuViewModes.Normalize(value),
                        nameof(WakuuConfigData.refineHpRatio) => NormalizeRefineHpRatio(value),
                        nameof(WakuuConfigData.refineCardLimit) => NormalizeRefineCardLimit(value),
                        nameof(WakuuConfigData.refineRelicLimit) => NormalizeRefineRelicLimit(value),
                        nameof(WakuuConfigData.hellwarSplitHpRatio) => NormalizeHellwarSplitHpRatio(value),
                        nameof(WakuuConfigData.hellwarActGainAmount) => NormalizeHellwarActGainAmount(value),
                        _ => NormalizeChoiceMode(value),
                    };
                    if (normalized == null)
                    {
                        LocalMultiControlLogger.Warn($"瓦库托管配置写入失败：非法的策略取值 {value}（key={key}）");
                        return false;
                    }

                    WakuuConfigData data = ReadConfigDataOrThrow();
                    // r83 修复：statBadgeCorner / statBadgeSource 此前落进 else 分支被写到了 vakuuBrain，
                    // 导致角标位置改不动（永远停在默认左下）、数据来源也改不动。
                    switch (key)
                    {
                        case nameof(WakuuConfigData.eventChoiceMode):
                            data.eventChoiceMode = normalized;
                            break;
                        case nameof(WakuuConfigData.cardPickMode):
                            data.cardPickMode = normalized;
                            break;
                        case nameof(WakuuConfigData.personalTier):
                            data.personalTier = normalized;
                            break;
                        case nameof(WakuuConfigData.statBadgeCorner):
                            data.statBadgeCorner = normalized;
                            break;
                        case nameof(WakuuConfigData.statBadgeSource):
                            data.statBadgeSource = normalized;
                            break;
                        case nameof(WakuuConfigData.vakuuViewMode):
                            data.vakuuViewMode = normalized;
                            break;
                        case nameof(WakuuConfigData.refineHpRatio):
                            data.refineHpRatio = normalized;
                            break;
                        case nameof(WakuuConfigData.refineCardLimit):
                            data.refineCardLimit = normalized;
                            break;
                        case nameof(WakuuConfigData.refineRelicLimit):
                            data.refineRelicLimit = normalized;
                            break;
                        case nameof(WakuuConfigData.hellwarSplitHpRatio):
                            data.hellwarSplitHpRatio = normalized;
                            break;
                        case nameof(WakuuConfigData.hellwarActGainAmount):
                            data.hellwarActGainAmount = normalized;
                            break;
                        case nameof(WakuuConfigData.vakuuCardPickTier):
                            data.vakuuCardPickTier = normalized;
                            break;
                        default:
                            data.vakuuBrain = normalized;
                            break;
                    }

                    WriteConfigData(data);
                    Apply(data, logChanges: true);
                    return true;
                }

                LocalMultiControlLogger.Warn($"瓦库托管配置写入失败：未知字符串配置项 {key}");
                return false;
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn($"瓦库托管配置写入异常（key={key}, value={value}）: {exception.Message}");
                return false;
            }
        }
    }

    /// <summary>
    /// 修正磁盘配置里的历史脏值（返回是否有改动），加载时自愈一次。
    ///
    /// 已知案例（r84 之前）：<c>TrySetAndSaveString</c> 的 if/else 链没认
    /// <c>statBadgeCorner</c>/<c>statBadgeSource</c>，把它们落进了最后的 else 写进 <c>vakuuBrain</c>，
    /// 于是磁盘上留下 `"vakuuBrain": "bottomRight"` 这类非法值。r84 已修掉写入路径，但**旧的脏值会一直留在盘上**
    /// （被 <see cref="NormalizeBrainMode"/> 兜成 heuristic，功能无影响，但日志与排查都容易误导）。
    /// 这里把所有字符串型策略字段归一到合法取值并写回；已合法则不写盘。
    /// </summary>
    public static bool TryRepairHistoricalValues(WakuuConfigData data)
    {
        string brain = NormalizeBrainMode(data.vakuuBrain) ?? ScoredBrainMode;
        string eventMode = NormalizeChoiceMode(data.eventChoiceMode) ?? RandomChoiceMode;
        string cardMode = NormalizeCardPickMode(data.cardPickMode) ?? LastChoiceMode;
        string tier = NormalizePersonalTier(data.personalTier) ?? CharacterFirstTier;
        string corner = WakuuStatBadgeCorner.Normalize(data.statBadgeCorner);
        string source = WakuuStatBadgeSource.Normalize(data.statBadgeSource);
        string viewMode = WakuuViewModes.Normalize(data.vakuuViewMode);
        // 炼化档位：宽松归一（非法值兜默认），避免手改脏值让功能落到未定义分支。
        string refineHpRatio = WakuuRefinePolicy.NormalizeHpRatio(data.refineHpRatio);
        string refineCardLimit = WakuuRefinePolicy.NormalizeCardLimit(data.refineCardLimit);
        string refineRelicLimit = WakuuRefinePolicy.NormalizeRelicLimit(data.refineRelicLimit);

        bool changed =
            brain != data.vakuuBrain
            || eventMode != data.eventChoiceMode
            || cardMode != data.cardPickMode
            || tier != data.personalTier
            || corner != data.statBadgeCorner
            || source != data.statBadgeSource
            || viewMode != data.vakuuViewMode
            || refineHpRatio != data.refineHpRatio
            || refineCardLimit != data.refineCardLimit
            || refineRelicLimit != data.refineRelicLimit;

        if (changed)
        {
            data.vakuuBrain = brain;
            data.eventChoiceMode = eventMode;
            data.cardPickMode = cardMode;
            data.personalTier = tier;
            data.statBadgeCorner = corner;
            data.statBadgeSource = source;
            data.vakuuViewMode = viewMode;
            data.refineHpRatio = refineHpRatio;
            data.refineCardLimit = refineCardLimit;
            data.refineRelicLimit = refineRelicLimit;
        }

        return changed;
    }

    /// <summary>规范化事件选择策略取值（first/last/random）；非法返回 null。</summary>
    public static string? NormalizeChoiceMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            FirstChoiceMode => FirstChoiceMode,
            LastChoiceMode => LastChoiceMode,
            RandomChoiceMode => RandomChoiceMode,
            _ => null,
        };
    }

    /// <summary>规范化卡牌选牌策略取值（first/last/random/rare）；非法返回 null。</summary>
    public static string? NormalizeCardPickMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            FirstChoiceMode => FirstChoiceMode,
            LastChoiceMode => LastChoiceMode,
            RandomChoiceMode => RandomChoiceMode,
            RareChoiceMode => RareChoiceMode,
            _ => null,
        };
    }

    /// <summary>规范化战斗决策大脑取值（heuristic/scored/auto）；非法返回 null。</summary>
    public static string? NormalizeBrainMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            HeuristicBrainMode => HeuristicBrainMode,
            ScoredBrainMode => ScoredBrainMode,
            AutoBrainMode => AutoBrainMode,
            _ => null,
        };
    }

    /// <summary>规范化个人统计偏好档位取值（characterFirst/volumeFirst/characterOnly）；非法返回 null。</summary>
    public static string? NormalizePersonalTier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            CharacterFirstTier => CharacterFirstTier,
            VolumeFirstTier => VolumeFirstTier,
            CharacterOnlyTier => CharacterOnlyTier,
            _ => null,
        };
    }

    /// <summary>
    /// 严格归一炼化血量比例档位（all / half / quarter）；空值 / 非法返回 null（供设置页写入口拒绝非法值）。
    /// 与 <see cref="WakuuRefinePolicy.NormalizeHpRatio"/>（宽松兜默认）分开：写入口要"拒绝"，读入口要"兜底"。
    /// </summary>
    public static string? NormalizeRefineHpRatio(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            WakuuRefinePolicy.HpRatioAll => WakuuRefinePolicy.HpRatioAll,
            WakuuRefinePolicy.HpRatioHalf => WakuuRefinePolicy.HpRatioHalf,
            WakuuRefinePolicy.HpRatioQuarter => WakuuRefinePolicy.HpRatioQuarter,
            _ => null,
        };
    }

    /// <summary>
    /// 严格归一炼化卡组档位（any / 20 / 5）；空值 / 非法返回 null（供设置页写入口拒绝非法值）。
    /// </summary>
    public static string? NormalizeRefineCardLimit(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            WakuuRefinePolicy.CardLimitAny => WakuuRefinePolicy.CardLimitAny,
            WakuuRefinePolicy.CardLimit20 => WakuuRefinePolicy.CardLimit20,
            WakuuRefinePolicy.CardLimit5 => WakuuRefinePolicy.CardLimit5,
            _ => null,
        };
    }

    /// <summary>
    /// 严格归一炼化遗物件数档位（any / 5 / 3 / 1）；空值 / 非法返回 null（供设置页写入口拒绝非法值）。
    /// </summary>
    public static string? NormalizeRefineRelicLimit(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            WakuuRefinePolicy.RelicLimitAny => WakuuRefinePolicy.RelicLimitAny,
            WakuuRefinePolicy.RelicLimit5 => WakuuRefinePolicy.RelicLimit5,
            WakuuRefinePolicy.RelicLimit3 => WakuuRefinePolicy.RelicLimit3,
            WakuuRefinePolicy.RelicLimit1 => WakuuRefinePolicy.RelicLimit1,
            _ => null,
        };
    }

    /// <summary>
    /// 严格归一【分裂精神】扣血档位（10 / 15 / 20）；空值 / 非法返回 null（供设置页写入口拒绝非法值）。
    /// 与 <see cref="HellwarSummonPolicy.NormalizeSplitHpRatio"/>（宽松兜默认）分开：写入口要"拒绝"、读入口要"兜底"。
    /// </summary>
    public static string? NormalizeHellwarSplitHpRatio(string? value)
    {
        return HellwarSummonPolicy.TryNormalizeSplitHpRatio(value, out string normalized) ? normalized : null;
    }

    /// <summary>
    /// 严格归一「每幕自动获得计数」档位（1 / 2 / 3）；空值 / 非法返回 null（供设置页写入口拒绝非法值）。
    /// </summary>
    public static string? NormalizeHellwarActGainAmount(string? value)
    {
        return HellwarSummonPolicy.TryNormalizeActGainAmount(value, out string normalized) ? normalized : null;
    }

    /// <summary>日志用：某档预设卡组是"内置默认"还是"自定义 N 张"（不打印全文，避免配置长时刷屏）。</summary>
    private static string DescribeDeckOverride(string? text)
    {
        IReadOnlyList<HellwarWarGodDeckEntry>? entries = HellwarWarGodDeckPlan.Parse(text);
        return entries == null ? "内置默认" : $"自定义{entries.Count}张";
    }

    private static void WriteConfigData(WakuuConfigData data)
    {
        string? directory = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(ConfigFilePath, WakuuConfigJson.Serialize(data));
    }

    /// <summary>读取磁盘配置；文件缺失/损坏时返回默认值底稿（默认=原版低语耳环行为）。</summary>
    private static WakuuConfigData ReadConfigDataOrThrow()
    {
        string path = ConfigFilePath;
        if (!File.Exists(path))
        {
            return new WakuuConfigData();
        }

        return WakuuConfigJson.Parse(File.ReadAllText(path)) ?? new WakuuConfigData();
    }

    public static void Reload(string source)
    {
        lock (_ioLock)
        {
            try
            {
                string path = ConfigFilePath;
                if (!File.Exists(path))
                {
                    // 首次运行写一份带注释说明的默认配置（JSON 本身不支持注释，注释写在日志里）。
                    WriteDefault(path);
                    LocalMultiControlLogger.Info($"瓦库托管配置不存在，已写入默认配置（默认=原版低语耳环行为）: {path}, source={source}");
                    Apply(new WakuuConfigData(), logChanges: true);
                    return;
                }

                string json = File.ReadAllText(path);
                WakuuConfigData? data;
                try
                {
                    data = WakuuConfigJson.Parse(json);
                }
                catch (JsonException exception)
                {
                    LocalMultiControlLogger.Warn($"瓦库托管配置解析失败，沿用当前生效值: {exception.Message}");
                    return;
                }

                if (data == null)
                {
                    LocalMultiControlLogger.Warn("瓦库托管配置为空，沿用当前生效值。");
                    return;
                }

                // 历史脏值自愈：把非法取值归一后写回（只改一次，之后盘上就是合法值）。
                if (TryRepairHistoricalValues(data))
                {
                    LocalMultiControlLogger.Warn(
                        "瓦库托管配置检测到历史脏值（如旧版把角标位置误写进 vakuuBrain），已自动归一并写回。");
                    WriteConfigData(data);
                }

                Apply(data, logChanges: true);
                LocalMultiControlLogger.Info($"瓦库托管配置已加载: source={source}, path={path}");
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn($"瓦库托管配置加载异常，沿用当前生效值: {exception.Message}");
            }
        }
    }

    private static void Apply(WakuuConfigData data, bool logChanges)
    {
        // r327：性能档位切换（加速/队列/并发）要在日志里留锚点，并把性能探针窗口复位 ——
        // 复测"开加速反而更卡"时才能在同一个局面里拿到干净的切换前后对比。
        bool fastWakuuPlayBefore = FastWakuuPlay;
        bool wakuuPlayQueueBefore = WakuuPlayQueue;
        bool wakuuPlayOverlapBefore = WakuuPlayOverlap;

        if (logChanges)
        {
            LocalMultiControlLogger.Info(
                $"瓦库托管生效配置: useVakuuForm={data.useVakuuForm}, playAllCards={data.playAllCards}, "
                + $"backgroundMode={data.backgroundMode}, suppressVanillaEarring={data.suppressVanillaEarring}, "
                + $"allVakuuAutoEndTurn={data.allVakuuAutoEndTurn}, "
                + $"seatHotkeySwitch={data.seatHotkeySwitch}, "
                + $"keepVakuuFormRelic={data.keepVakuuFormRelic}, "
                + $"autoClaimCards={data.autoClaimCards}, autoClaimGoldRelics={data.autoClaimGoldRelics}, "
                + $"vakuuCardPickTier={WakuuCardPickPolicy.NormalizeTier(data.vakuuCardPickTier)}, "
                + $"autoClaimPotions={data.autoClaimPotions}, "
                + $"autoChooseEvents={data.autoChooseEvents}, autoRestChoice={data.autoRestChoice}, "
                + $"autoUsePotions={data.autoUsePotions}, "
                + $"neowAutoChoose={data.neowAutoChoose}, skadaAssist={data.skadaAssist}, "
                + $"smartPick={data.smartPick}, smartEnchant={data.smartEnchant}, "
                + $"extraCrossCharacterCardReward={data.extraCrossCharacterCardReward}, "
                + $"personalRecorder={data.personalRecorder}, personalAssist={data.personalAssist}, "
                + $"shopAssist={data.shopAssist}, shopAssistBuyNoData={data.shopAssistBuyNoData}, "
                + $"shopAssistBuyRelics={data.shopAssistBuyRelics}, shopAssistBuyPotions={data.shopAssistBuyPotions}, "
                + $"shopAssistBuyRemoval={data.shopAssistBuyRemoval}, "
                + $"blitzShopAutoBuy={data.blitzShopAutoBuy}, "
                + $"statBadge={data.statBadge}, " + $"statBadgeCorner={WakuuStatBadgeCorner.Normalize(data.statBadgeCorner)}, statBadgeSource={WakuuStatBadgeSource.Normalize(data.statBadgeSource)}, petHpBadge={data.petHpBadge}, seatStatusBadge={data.seatStatusBadge}, activeSeatAura={data.activeSeatAura}, seatIndexLabel={data.seatIndexLabel}, switchArrows={data.switchArrows}, alwaysShowPartyStatus={data.alwaysShowPartyStatus}, skipTurnStartDrawAnim={data.skipTurnStartDrawAnim}, fastVakuuPlay={data.fastVakuuPlay}, vakuuPlayQueue={data.vakuuPlayQueue}, vakuuPlayOverlap={data.vakuuPlayOverlap}, vakuuViewMode={WakuuViewModes.Normalize(data.vakuuViewMode)}, "
                + $"personalTier={NormalizePersonalTier(data.personalTier) ?? CharacterFirstTier}, "
                + $"purifyVakuu={data.purifyVakuu}, uniteVakuu={data.uniteVakuu}, "
                + $"refineVakuu={data.refineVakuu}, "
                + $"refineHpRatio={WakuuRefinePolicy.NormalizeHpRatio(data.refineHpRatio)}, "
                + $"refineCardLimit={WakuuRefinePolicy.NormalizeCardLimit(data.refineCardLimit)}, "
                + $"refineRelicLimit={WakuuRefinePolicy.NormalizeRelicLimit(data.refineRelicLimit)}, "
                + $"refineTakeVakuuAssets={data.refineTakeVakuuAssets}, "
                + $"refineTakeVakuuPotions={data.refineTakeVakuuPotions}, "
                + $"hellwarGod={data.hellwarGod}, "
                + $"fourElements={data.fourElements}, "
                + $"hellwarSplitHpRatio={HellwarSummonPolicy.NormalizeSplitHpRatio(data.hellwarSplitHpRatio)}, "
                + $"hellwarSplitFree={data.hellwarSplitFree}, "
                + $"hellwarActGain={data.hellwarActGain}, "
                + $"hellwarActGainAmount={HellwarSummonPolicy.NormalizeActGainAmount(data.hellwarActGainAmount)}, "
                + $"hellwarEndlessAncient={data.hellwarEndlessAncient}, "
                + $"hellwarDeck(普通/罕见/稀有/先古)={DescribeDeckOverride(data.hellwarDeckCommon)}/"
                + $"{DescribeDeckOverride(data.hellwarDeckRare)}/{DescribeDeckOverride(data.hellwarDeckEpic)}/"
                + $"{DescribeDeckOverride(data.hellwarDeckAncient)}, "
                + $"restSiteOptionScroll={data.restSiteOptionScroll}, "
                + $"eventChoiceMode={data.eventChoiceMode}, cardPickMode={data.cardPickMode}, "
                + $"vakuuBrain={data.vakuuBrain}, coopBotsSeats={data.coopBotsSeats}");
        }

        UseVakuuForm = data.useVakuuForm;
        PlayAllCards = data.playAllCards;
        AllVakuuAutoEndTurn = data.allVakuuAutoEndTurn;
        SeatHotkeySwitch = data.seatHotkeySwitch;
        BackgroundMode = data.backgroundMode;
        SuppressVanillaEarring = data.suppressVanillaEarring;
        KeepWakuuFormRelic = data.keepVakuuFormRelic;
        AutoClaimCards = data.autoClaimCards;
        CardPickTier = WakuuCardPickPolicy.NormalizeTier(data.vakuuCardPickTier);
        CardPickTierValue = WakuuCardPickPolicy.ParseTier(CardPickTier);
        AutoClaimGoldRelics = data.autoClaimGoldRelics;
        AutoClaimPotions = data.autoClaimPotions;
        AutoChooseEvents = data.autoChooseEvents;
        AutoRestChoice = data.autoRestChoice;
        PurifyWakuu = data.purifyVakuu;
        UniteVakuu = data.uniteVakuu;
        RefineVakuu = data.refineVakuu;
        RefineHpRatio = WakuuRefinePolicy.NormalizeHpRatio(data.refineHpRatio);
        RefineCardLimit = WakuuRefinePolicy.NormalizeCardLimit(data.refineCardLimit);
        RefineRelicLimit = WakuuRefinePolicy.NormalizeRelicLimit(data.refineRelicLimit);
        RefineTakeVakuuAssets = data.refineTakeVakuuAssets;
        RefineTakeVakuuPotions = data.refineTakeVakuuPotions;
        VakuuDaddy = data.vakuuDaddy;
        HellwarGod = data.hellwarGod;
        FourElements = data.fourElements;
        HellwarSplitHpRatio = HellwarSummonPolicy.NormalizeSplitHpRatio(data.hellwarSplitHpRatio);
        HellwarSplitFree = data.hellwarSplitFree;
        HellwarActGain = data.hellwarActGain;
        HellwarActGainAmount = HellwarSummonPolicy.NormalizeActGainAmount(data.hellwarActGainAmount);
        HellwarEndlessAncient = data.hellwarEndlessAncient;
        // 预设卡组：原始文本照收（空 = 用内置默认），解析在召唤时做（见 HellwarWarGodDecks.Resolve）。
        HellwarDeckCommon = data.hellwarDeckCommon;
        HellwarDeckRare = data.hellwarDeckRare;
        HellwarDeckEpic = data.hellwarDeckEpic;
        HellwarDeckAncient = data.hellwarDeckAncient;
        RestSiteOptionScroll = data.restSiteOptionScroll;
        AutoUsePotions = data.autoUsePotions;
        NeowAutoChoose = data.neowAutoChoose;
        SkadaAssist = data.skadaAssist;
        SmartPick = data.smartPick;
        SmartEnchant = data.smartEnchant;
        ExtraCrossCharacterCardReward = data.extraCrossCharacterCardReward;
        PersonalRecorder = data.personalRecorder;
        PersonalAssist = data.personalAssist;
        ShopAssist = data.shopAssist;
        ShopAssistBuyNoData = data.shopAssistBuyNoData;
        ShopAssistBuyRelics = data.shopAssistBuyRelics;
        ShopAssistBuyPotions = data.shopAssistBuyPotions;
        ShopAssistBuyRemoval = data.shopAssistBuyRemoval;
        StatBadge = data.statBadge;
        StatBadgeCorner = WakuuStatBadgeCorner.Normalize(data.statBadgeCorner);
        StatBadgeSource = WakuuStatBadgeSource.Normalize(data.statBadgeSource);
        PetHpBadge = data.petHpBadge;
        SeatStatusBadge = data.seatStatusBadge;
        ActiveSeatAura = data.activeSeatAura;
        SeatIndexLabel = data.seatIndexLabel;
        SwitchArrows = data.switchArrows;
        AlwaysShowPartyStatus = data.alwaysShowPartyStatus;
        BlitzShopAutoBuy = data.blitzShopAutoBuy;
        SkipTurnStartDrawAnim = data.skipTurnStartDrawAnim;
        FastWakuuPlay = data.fastVakuuPlay;
        WakuuPlayQueue = data.vakuuPlayQueue;
        WakuuPlayOverlap = data.vakuuPlayOverlap;
        ViewMode = WakuuViewModes.Normalize(data.vakuuViewMode);
        PersonalTier = NormalizePersonalTier(data.personalTier) ?? CharacterFirstTier;
        EventChoiceMode = NormalizeChoiceMode(data.eventChoiceMode) ?? RandomChoiceMode;
        CardPickMode = NormalizeCardPickMode(data.cardPickMode) ?? LastChoiceMode;
        BrainMode = NormalizeBrainMode(data.vakuuBrain) ?? ScoredBrainMode;
        // 原始文本照收（解析/非法值过滤在 CoopBotsSeatPlan，配置损坏不该让加载失败）。
        CoopBotsSeats = data.coopBotsSeats;

        // 配置变化 → 大脑缓存失效（下次主循环用新开关值重新创建）。
        WakuuBrainFactory.Reset();

        // r327：性能相关档位（加速 / 队列 / 并发）变化 → 打锚点 + 复位性能窗口（同局 A/B 判读用）。
        if (fastWakuuPlayBefore != FastWakuuPlay
            || wakuuPlayQueueBefore != WakuuPlayQueue
            || wakuuPlayOverlapBefore != WakuuPlayOverlap)
        {
            LocalPerfProbe.NotifyConfigChanged(
                $"fastVakuuPlay={fastWakuuPlayBefore}->{FastWakuuPlay}, "
                + $"vakuuPlayQueue={wakuuPlayQueueBefore}->{WakuuPlayQueue}, "
                + $"vakuuPlayOverlap={wakuuPlayOverlapBefore}->{WakuuPlayOverlap}");
        }
    }

    private static void WriteDefault(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, WakuuConfigJson.Serialize(new WakuuConfigData()));
    }
}

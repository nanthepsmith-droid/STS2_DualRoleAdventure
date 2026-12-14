using System;
using System.Collections.Generic;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// 补丁域分组（维护性改进 2.3：PatchAll 分组隔离）。
///
/// 分组目标：单个补丁崩溃不再拖垮整个 mod 初始化——按域逐个 try-catch 应用，
/// 失败组打 Error 并跳过、其余组继续；Core（本地多控运行基座）失败即停
/// （不再应用后续补丁组，避免在错误基线上继续运行）。
/// </summary>
internal enum PatchDomain
{
    /// <summary>本地多控运行基座：网络回环/运行主控/同步器/归属钉住/选牌串行化与本地选牌判定。失败即停。</summary>
    Core,

    /// <summary>大厅/创建游戏/角色选择/地图。</summary>
    Lobby,

    /// <summary>战斗流程适配：回合切换/出牌弃牌/药水遗物效果/火堆房间流程。</summary>
    Combat,

    /// <summary>奖励流程。</summary>
    Rewards,

    /// <summary>瓦库托管（自动选择/自动出牌/自动领取/自动投掷）。</summary>
    Wakuu,

    /// <summary>纯 UI 表现层：节点显示/焦点/输入路由/按钮。</summary>
    Ui,

    /// <summary>第三方 mod 适配（反射字符串目标，如 Koishi 本我修复）。</summary>
    ThirdParty,
}

/// <summary>
/// 补丁类 → 域 的集中映射（KEY 为【顶层】补丁类简名 Type.Name）。
///
/// 嵌套补丁类（容器类内部，如 LocalPlayerLimitNetworkPatch 的网络回环嵌套类）
/// 通过 <see cref="ResolveFor"/> 向上沿 DeclaringType 继承容器的域，无需登记。
///
/// 新增补丁类必须在此登记；未登记类启动时打 Warn 并按「隔离组」兜底应用
/// （测试 PatchDomainMapTests 强制校验：所有 [HarmonyPatch] 类均可解析到域）。
/// </summary>
internal static class PatchDomainMap
{
    /// <summary>顶层补丁类简名 → 域。由影响分析（2026-08-31）逐个核对，勿随意改。</summary>
    internal static readonly IReadOnlyDictionary<string, PatchDomain> ByTypeName =
        new Dictionary<string, PatchDomain>
        {
            // ============ Core：本地多控运行基座（失败即停） ============
            // 网络回环 / 运行主控
            ["LocalPlayerLimitNetworkPatch"] = PatchDomain.Core,
            ["LocalMultiControlPatch"] = PatchDomain.Core,
            // 选牌串行化 / 归属钉住 / 本地选牌判定
            ["NPlayerHandSelectCardsSerializationPatch"] = PatchDomain.Core,
            ["CardSelectCmdPatch"] = PatchDomain.Core,
            ["CardSelectForegroundSwitchPatch"] = PatchDomain.Core,
            // 0.113：选择器栈从 CardSelectCmd 搬到 CardSelectorStack（按玩家分栈）
            ["CardSelectorStackGetSelectorGuardPatch"] = PatchDomain.Core,
            // 战斗胜利结算四段探针（0.113：战神局"敌人死了但不结算"的定位工具，行为零变化）
            ["CombatManagerEndCombatProbePatch"] = PatchDomain.Core,
            ["CombatManagerEndCombatNoArgProbePatch"] = PatchDomain.Core,
            ["PlayerReviveBeforeCombatEndProbePatch"] = PatchDomain.Core,
            ["HookAfterCombatEndProbePatch"] = PatchDomain.Core,
            ["CombatRoomOnCombatEndedProbePatch"] = PatchDomain.Core,
            ["CardSelectManualConfirmationPatch"] = PatchDomain.Core,
            ["CardSelectDeckScenarioPatch"] = PatchDomain.Core,
            ["CardPileAddForegroundContextPinPatch"] = PatchDomain.Core,
            ["CardTransformNetIdPinPatch"] = PatchDomain.Core,
            ["RelicSelectCmdPatch"] = PatchDomain.Core,
            ["RelicCmdObtainPatch"] = PatchDomain.Core,
            ["RelicCmdRemovePatch"] = PatchDomain.Core,
            ["PotionManualUseTargetPatch"] = PatchDomain.Core,
            // 同步器 / 镜像 / 选择上下文
            ["EventSynchronizerBeginEventPatch"] = PatchDomain.Core,
            ["EventSynchronizerPatch"] = PatchDomain.Core,
            ["EventSynchronizerChooseOptionForEventPatch"] = PatchDomain.Core,
            ["MapSelectionSynchronizerPatch"] = PatchDomain.Core,
            ["ActChangeSynchronizerPatch"] = PatchDomain.Core,
            ["RestSiteSynchronizerBeginRestSitePatch"] = PatchDomain.Core,
            ["RestSiteSynchronizerChooseLocalOptionPatch"] = PatchDomain.Core,
            ["TreasureRoomRelicSynchronizerPatch"] = PatchDomain.Core,
            ["TreasureRoomRelicSynchronizerBeginPatch"] = PatchDomain.Core,
            // 0.114：宝箱多轮（`_rounds`/`_currentRound`）⇒ 原版每轮都会给"假玩家"随机代投，
            // 本地多控里每席都是人 ⇒ 整条代投在本地多控会话里跳过（见补丁类注释）
            ["TreasureRoomRelicDummyVoteSuppressPatch"] = PatchDomain.Core,
            ["OneOffSynchronizerSpoilsMapPatch"] = PatchDomain.Core,
            ["RewardsSetSynchronizerSelectLocalRewardPatch"] = PatchDomain.Core,
            ["SynchronizationOwnershipLogPatch"] = PatchDomain.Core,
            ["RewardCardMirrorPatch"] = PatchDomain.Core,
            ["RewardPotionMirrorPatch"] = PatchDomain.Core,
            ["PlayerGainGoldMirrorPatch"] = PatchDomain.Core,
            ["PlayerLoseGoldMirrorPatch"] = PatchDomain.Core,
            ["PlayerChoiceSynchronizerPatch"] = PatchDomain.Core,
            ["GameActionPlayerChoiceContextPatch"] = PatchDomain.Core,
            ["HookPlayerChoiceContextPatch"] = PatchDomain.Core,
            ["HookPlayerChoiceContextLocalPatch"] = PatchDomain.Core,
            // r409 探针：hook 选牌的 _localPlayerId 与真实发起者不一致（0.114 上游同型症状的定位锚点；只记日志）
            ["HookPlayerChoiceContextBegunMismatchProbePatch"] = PatchDomain.Core,
            // r410：读档校验噪音过滤（Log.Warn + ProgressSaveManager.LoadProgress；只压「未知 mod 内容 + 非致命」）。
            // 放 Lobby 域（存档/档案加载），失败时不影响本地多控运行基座。
            // r419：「Progress parse」读档校验噪音过滤已**拆成独立的本地 mod**
            // （`D:\Download\pain\ProgressParseNoiseFilter\`，不进 git / 不发布）— 这里不再登记。
            ["PlayerChoiceSynchronizerWaitForRemoteChoicePatch"] = PatchDomain.Core,
            // BUG-23 方案 A：瓦库席位的「远端选择」防软锁兜底（第三方自绘选牌不再卡死；该次选择被跳过）
            // r264：闸门并入「临时席位（战神）」—— 它也没人会回答它的选择
            ["PlayerChoiceSynchronizerRemoteChoiceFallbackPatch"] = PatchDomain.Core,
            // r264：战神（临时席位）的 choiceId 改道到独立序列（原版按槽位索引记账 ⇒ 不在
            // runState.Players 里的战神 slotIndex=-1 ⇒ `_choiceIds[-1]` 越界打死 turn loop；见 AE-24）
            ["PlayerChoiceSynchronizerTemporarySeatReserveChoiceIdPatch"] = PatchDomain.Core,
            ["PlayerChoiceSynchronizerTemporarySeatGetChoiceIdPatch"] = PatchDomain.Core,
            // r265：悬停模型追踪的结构外成员护栏（`_hoveredModels[GetPlayerSlotIndex(p)]`，战神 = -1；
            // 实机从未触发，属"防万一"，见 AE-24）
            ["HoveredModelTrackerForeignSeatGuardPatch"] = PatchDomain.Core,
            // r271：特效播放入口的 null 目标护栏（第三方坏怪 + 第三方开战特效 ⇒ NRE 冒穿 turn loop；
            // 吞 NRE 只损失特效，战斗流程照常 —— 见 VfxCmdNullTargetGuardPatch 类注释）
            ["VfxCmdNullTargetGuardPatch"] = PatchDomain.Combat,
            // r272：坏怪视觉坐标护栏（无视觉怪的 Vector2 getter 兜 (0,0)，引用类型返回刻意不兜 ——
            // 见 NCreatureVisualsGuardPatch 类注释）
            ["NCreatureVisualsGuardPatch"] = PatchDomain.Combat,
            ["HookEnqueueForegroundPatch"] = PatchDomain.Core,
            ["ActionQueueSynchronizerRequestEnqueueFailSafePatch"] = PatchDomain.Core,
            ["MoveToMapCoordRestSiteCompletionPatch"] = PatchDomain.Core, // 火堆后出发黑屏（同步补完）
            // 整局进度写入：本地多控回环平台（None）下按真实平台重新认本地玩家（r155，BUG-20）
            ["ProgressSaveManagerUpdateWithRunDataPatch"] = PatchDomain.Core,
            // 每日挑战（r156）：本地多控每日局禁止上传排行榜分数（伪玩家 id 会污染每日榜）
            ["DailyRunUtilityUploadScorePatch"] = PatchDomain.Core,

            // ============ Lobby：大厅 / 创建 / 角色选择 / 地图 ============
            ["LoadRunLobbyPatch"] = PatchDomain.Lobby,
            ["RunLobbyPatch"] = PatchDomain.Lobby,
            ["StartRunLobbyPatch"] = PatchDomain.Lobby,
            ["StartRunLobbyReadyFixPatch"] = PatchDomain.Lobby,
            ["StartRunLobbySetReadyPatch"] = PatchDomain.Lobby,
            ["NCharacterSelectButtonOnPressPatch"] = PatchDomain.Lobby,
            ["NCharacterSelectButtonSelectPatch"] = PatchDomain.Lobby,
            ["NCharacterSelectLocalCountButtonsOpenPatch"] = PatchDomain.Lobby,
            ["NCharacterSelectLocalCountButtonsProcessPatch"] = PatchDomain.Lobby,
            ["NCharacterSelectLocalCountButtonsClosePatch"] = PatchDomain.Lobby,
            ["NCharacterSelectScreenOpenPatch"] = PatchDomain.Lobby,
            ["NCharacterSelectScreenPatch"] = PatchDomain.Lobby,
            ["NCharacterSelectScreenSelectCharacterPatch"] = PatchDomain.Lobby,
            ["NCustomRunEmbarkGuardPatch"] = PatchDomain.Lobby,
            ["NCustomRunLocalCountButtonsOpenPatch"] = PatchDomain.Lobby,
            ["NCustomRunLocalCountButtonsProcessPatch"] = PatchDomain.Lobby,
            ["NCustomRunLocalCountButtonsClosePatch"] = PatchDomain.Lobby,
            ["NCustomRunScreenLocalPlayersPatch"] = PatchDomain.Lobby,
            ["NCustomRunScreenLocalPlayersProcessPatch"] = PatchDomain.Lobby,
            ["NCustomRunSelectionSyncOpenPatch"] = PatchDomain.Lobby,
            ["NCustomRunSelectionSyncPlayerChangedPatch"] = PatchDomain.Lobby,
            ["NCustomRunSelectionSyncProcessPatch"] = PatchDomain.Lobby,
            // 联机菜单入口：注入「单人多角色」卡片 + 下方两个模式小按钮（r158 零劫持）
            ["NMultiplayerHostSubmenuPatch"] = PatchDomain.Lobby,
            // 0.113：原版 _Ready 之后还会 RefreshButtons() 改可见性 ⇒ 再重排一次卡片行
            ["NMultiplayerHostSubmenuRefreshPatch"] = PatchDomain.Lobby,
            ["NMultiplayerHostSubmenuOfficialEntryGuardPatch"] = PatchDomain.Lobby,
            ["NMultiplayerLoadGameScreenPatch"] = PatchDomain.Lobby,
            ["NMultiplayerSubmenuHostRoutePatch"] = PatchDomain.Lobby,
            ["NMultiplayerSubmenuPatch"] = PatchDomain.Lobby,
            ["NRemoteLobbyPlayerReadyPatch"] = PatchDomain.Lobby,
            // 每日挑战（Daily）本地多控接入（r156）：异步大厅 reconcile / 按日期种子分配角色 / 出征前校正。
            // 入口不再是补丁：官方 Daily 按钮保持原样（还给玩家），本机多角色改由联机菜单注入的
            // 「单人每日挑战」卡片调用 LocalDailySelfCoopEntry.Enter 进入。
            ["NDailyRunScreenLocalPlayersOpenPatch"] = PatchDomain.Lobby,
            ["NDailyRunScreenLocalPlayersProcessPatch"] = PatchDomain.Lobby,
            ["NDailyRunScreenLocalPlayersClosePatch"] = PatchDomain.Lobby,
            ["NDailyRunEmbarkGuardPatch"] = PatchDomain.Lobby,
            // 0.113 两个新模式（Dread 恐惧 / Blitz 闪电战）的本地多控接入（r351）：
            // 官方入口保持原样，本机多角色改由联机菜单注入的「本地·恐惧 / 本地·闪电战」小按钮进入。
            ["NDreadScreenLocalSeatsOpenPatch"] = PatchDomain.Lobby,
            ["NDreadScreenLocalSeatsProcessPatch"] = PatchDomain.Lobby,
            ["NDreadScreenLocalSeatsClosePatch"] = PatchDomain.Lobby,
            ["NDreadEmbarkGuardPatch"] = PatchDomain.Lobby,
            ["NBlitzScreenLocalSeatsOpenPatch"] = PatchDomain.Lobby,
            ["NBlitzScreenLocalSeatsProcessPatch"] = PatchDomain.Lobby,
            ["NBlitzScreenLocalSeatsClosePatch"] = PatchDomain.Lobby,
            ["NBlitzEmbarkGuardPatch"] = PatchDomain.Lobby,

            // ============ Combat：战斗流程 ============
            ["CardManualPlayContextPatch"] = PatchDomain.Combat,
            // 改进-2 / 方案 D 队列路径出牌加速：瓦库自己的队列出牌强制跳过卡牌堆演出与收尾固定等待
            ["CardPlayVisualsSkipPatch"] = PatchDomain.Combat,
            ["NCardPlayQueueOnActionEnqueuedFailSafePatch"] = PatchDomain.Combat,
            ["NCardPlayQueueActionEnqueuedGuardPatch"] = PatchDomain.Combat,
            ["CombatManagerPatch"] = PatchDomain.Combat,
            ["CombatManagerReadyEnemyTurnPatch"] = PatchDomain.Combat,
            ["CombatManagerSetupPlayerTurnForegroundPatch"] = PatchDomain.Combat,
            ["CombatManagerDoTurnEndForegroundPatch"] = PatchDomain.Combat,
            ["CombatManagerFlushPlayerHandForegroundPatch"] = PatchDomain.Combat,
            ["CreatureCmdKillWinCheckPatch"] = PatchDomain.Combat,
            // r404：原版「PlayCardAction 在 Canceled 状态下跑完」的 ERROR 噪声（排队期间目标阵亡的竞态）
            // 降级成我们自己的 INFO（行为不变，只压日志/Sentry；其它动作类型原样保留）
            ["GameActionCanceledNoiseFilterPatch"] = PatchDomain.Combat,
            ["CrystalSpherePaymentPlanPatch"] = PatchDomain.Combat,
            ["CrystalSphereUncoverFuturePatch"] = PatchDomain.Combat,
            ["CrystalSphereMinigameProceedGuardPatch"] = PatchDomain.Combat,
            ["EndPlayerTurnActionPatch"] = PatchDomain.Combat,
            ["EntropyPowerPatch"] = PatchDomain.Combat,
            ["FoulPotionMerchantTargetPatch"] = PatchDomain.Combat,
            ["FoulPotionOnUsePatch"] = PatchDomain.Combat,
            ["LavaRockPatch"] = PatchDomain.Combat,
            ["NCombatRoomPatch"] = PatchDomain.Combat,
            // BUG-42（2026-11-04）：战斗中重排时把「谁是 me」钉回开局那一席，避免两人立绘左右对调
            ["NCombatRoomPositionSeatPinPatch"] = PatchDomain.Combat,
            ["NCombatRoomReadyForegroundPatch"] = PatchDomain.Combat,
            ["NEndTurnButtonPatch"] = PatchDomain.Combat,
            ["PaelsWingPatch"] = PatchDomain.Combat,
            // 2026-12-01：敌人意图伤害按「当前受控席位」重算（原版用 LocalContext.GetMe，会显示成别的席位）
            ["AttackIntentForegroundDamagePatch"] = PatchDomain.Combat,
            ["SpoilsMapPatch"] = PatchDomain.Combat,
            ["StaleCombatActionJanitorTriggerPatch"] = PatchDomain.Combat,
            ["ThievingHopperPatch"] = PatchDomain.Combat,
            ["ToolboxPatch"] = PatchDomain.Combat,
            ["UsePotionActionWatchdogPatch"] = PatchDomain.Combat,
            // 0.115 适配（r460）：伤害流水线会把 GetDamageResults 算两遍 ⇒ 标出「实结算遍」，供【我挡】只在那一遍吃格挡
            ["WakuuShieldDamagePassPatch"] = PatchDomain.Combat,
            // TODO §待办-1（2026-12-01）：药水「喝了没反应 / 卡在半路」轨迹锚点（只加日志、不改行为）
            ["PotionUseTracePatch"] = PatchDomain.Combat,
            // 火堆流程（选项 / 守卫）
            ["RestSiteOptionPatch"] = PatchDomain.Combat,
            ["HealRestSiteOptionPatch"] = PatchDomain.Combat,
            ["NRestSiteRoomAfterSelectingOptionPatch"] = PatchDomain.Combat,
            ["NRestSiteRoomHoverGuardPatch"] = PatchDomain.Combat,
            ["NRestSiteButtonSelectGuardPatch"] = PatchDomain.Combat,
            ["NRestSiteRoomReadyPatch"] = PatchDomain.Combat,

            // ============ Rewards：奖励流程 ============
            ["CardRewardPatch"] = PatchDomain.Rewards,
            ["CombatRoomOfferRoomEndRewardsPatch"] = PatchDomain.Rewards,
            ["NCardRewardSelectionScreenAutoClaimPatch"] = PatchDomain.Rewards,
            ["NRewardButtonLabelPatch"] = PatchDomain.Rewards,
            ["NRewardButtonMergedRewardSelectPatch"] = PatchDomain.Rewards,
            ["RewardsCmdOfferCustomPatch"] = PatchDomain.Rewards,
            ["RewardsCmdPatch"] = PatchDomain.Rewards,
            // 2026-12-01：点开别人那份奖励前先切到归属席位（真人席位才切，瓦库自动领取不切）
            ["RewardSelectSwitchForegroundPatch"] = PatchDomain.Rewards,
            ["RewardsSetPatch"] = PatchDomain.Rewards,

            // ============ Wakuu：瓦库托管 ============
            // BUG-29 第三轮（r201）：变换期间把被第三方钉回托管席位的上下文拉回安全值
            ["CardTransformAutomatedSeatContextGuardPatch"] = PatchDomain.Wakuu,
            ["CardSelectHandScenarioPatch"] = PatchDomain.Wakuu,
            ["CardSelectWakuuTurnStartAutoAnswerPatch"] = PatchDomain.Wakuu,
            // BUG-23 方案 B：第三方自绘选牌界面（NChooseACardSelectionScreen）由瓦库自动作答
            ["NChooseACardSelectionScreenAutoAnswerPatch"] = PatchDomain.Wakuu,
            ["MerchantRoomEnterFoulThrowPatch"] = PatchDomain.Wakuu,
            // 0.115 适配（r461）：商店离店会 await WaitForAllPlayersLeaving，假席位永不满 ⇒ 转场黑屏
            ["MerchantSynchronizerLeaveWaitPatch"] = PatchDomain.Wakuu,
            ["PotionProcuredAutoDrinkPatch"] = PatchDomain.Wakuu,
            ["WakuuEventEnchantAutoAnswerPatch"] = PatchDomain.Wakuu,
            // r398：变化牌登记（变化成指定一张牌 ⇒ 出牌按消耗牌处理）—— CardCmd.Transform 前缀登记结果实例
            ["WakuuTransformReplacementRecordPatch"] = PatchDomain.Wakuu,
            ["WhisperingEarringPatch"] = PatchDomain.Wakuu,
            // 托管遗物守卫（r83）：第三方"吞噬/移除遗物"效果不得移除【瓦库形态】
            ["PlayerRemoveRelicInternalGuardPatch"] = PatchDomain.Wakuu,
            // 个人偏好记录器（三级决策链第①级数据源）：整局归因 / 真人卡牌领奖 / 真人事件点选
            ["PersonalRunEndPatch"] = PatchDomain.Wakuu,
            ["PersonalCardRewardPickPatch"] = PatchDomain.Wakuu,
            ["PersonalGridCardPickPatch"] = PatchDomain.Wakuu,
            ["PersonalShopPurchasePatch"] = PatchDomain.Wakuu,
            ["PersonalDeckRemovalPatch"] = PatchDomain.Wakuu,
            ["PersonalEventClickPatch"] = PatchDomain.Wakuu,
            // ④ 瓦库的爹（r226/r227）：内容层早期挂点 —— LocManager 就绪后注入卡牌/遗物本地化
            // （主菜单卡牌库/遗物库之前）、ModelDb.Preload 后校验自定内容入池（卡池冻结那一刻，不必进局）
            ["WakuuDaddyContentPatch"] = PatchDomain.Wakuu,
            // 战灵召唤（原 ④「地狱战神」）Phase 1：同款内容层早期挂点（LocManager 就绪后注入遗物/休息处选项本地化、
            // ModelDb.Preload 后打"【地狱耳环】已就绪"锚点）。
            ["HellwarContentPatch"] = PatchDomain.Wakuu,
            // 四权之神（2026-12-04）：同款内容层早期挂点（LocManager 就绪后注入遗物 / 三色 buff / 休息处选项本地化、
            // ModelDb.Preload 后打"遗物已就绪"锚点）。
            ["FourElementsContentPatch"] = PatchDomain.Wakuu,
            // 瓦库形态 / 永久低语耳环（r322）：同款早期挂点 —— 这两件遗物的本地化原来只在 mod 初始化（空转）
            // 与"进局"两处注入 ⇒ **没进局**的主菜单「载入历史」读它们时缺键（BaseLib 打 WARN 并返回垃圾串）。
            ["WakuuRelicContentPatch"] = PatchDomain.Wakuu,
            // 战灵召唤 Phase 3（r249）：让 `LocalContext.GetMe(IPlayerCollection)` 认**临时席位（战神）**——
            // 战神刻意不进 `runState.Players`，而出牌路径上大量 UI/状态刷新会 `GetMe(runState)`，
            // 原实现 `?? throw` ⇒ 战神一出牌就抛（r249 实机：牌打不出去 + 回合卡死，见 references 坑 AE-7）。
            ["LocalContextTemporarySeatGetMePatch"] = PatchDomain.Wakuu,
            // ④ 瓦库的爹（r228）：【合体】的「本回合混抽/混弃」两条挂点（CardPileCmd.Draw 前缀搬牌 /
            // CardCmd.DiscardAndDraw 前缀改归属），只在打过【合体】的那名玩家身上生效
            ["WakuuDaddyMergePilePatch"] = PatchDomain.Wakuu,

            // ============ Ui：纯 UI 表现层 ============
            // BGM 探针（r291）：只读诊断，不改行为（§待查-9「局内经常没背景音乐」）
            // 2026-12-01（候选-4）：房间推进守卫的前置审计（只记录，不拦截）
            ["RoomProceedAuditPatch"] = PatchDomain.Ui,
            ["BgmProbeRunMusicPatch"] = PatchDomain.Ui,
            ["BgmProbeAudioManagerPatch"] = PatchDomain.Ui,
            ["CardPileHandVisualOwnerGuardPatch"] = PatchDomain.Ui,
            ["NCombatRoomGhostHandsPatch"] = PatchDomain.Ui,
            // 2026-12-07：F8 幽灵手牌开关已并进 NGameInputPatch（保证"改键捕获"优先吃掉按键），
            // 独立的 GhostHandsHotkeysPatch 已删除。
            ["NCardCreateHiddenCardGuardPatch"] = PatchDomain.Ui,
            ["NCombatCardPilePatch"] = PatchDomain.Ui,
            ["NCombatUiReadyPatch"] = PatchDomain.Ui,
            ["NCombatUiActivatePatch"] = PatchDomain.Ui,
            // 2026-11-20 黑屏：进战斗房时 `NCombatUi.Activate` 里 `LocalContext.GetMe(combatState)` 抛
            // "Local player not found in combat"（上下文席位不在本场战斗里）⇒ 房间装一半 ⇒ 全黑。
            // 兜底 = 只在"有值却不在本场"时临时钉到本场存在的本地席位，返回即还原。
            ["NCombatUiActivateContextGuardPatch"] = PatchDomain.Ui,
            ["NCombatUiDeactivatePatch"] = PatchDomain.Ui,
            ["NCombatUiEnablePatch"] = PatchDomain.Ui,
            ["NCombatUiDisablePatch"] = PatchDomain.Ui,
            ["NCombatUiExitPatch"] = PatchDomain.Ui,
            ["NEndTurnButtonLifecyclePatch"] = PatchDomain.Ui,
            // r356：回合开始时上下文席位为空/不在战斗里 ⇒ 临时钉住（防原版 OnTurnStarted 里
            // `GetMe` 返回 null 后 `me.PlayerCombatState` NRE ⇒ turn loop died）
            ["NEndTurnButtonOnTurnStartedContextGuardPatch"] = PatchDomain.Ui,
            ["NEventRoomPatch"] = PatchDomain.Ui,
            ["NEventRoomOptionButtonPatch"] = PatchDomain.Ui,
            ["NGameInputPatch"] = PatchDomain.Ui,
            ["NHandImageCollectionUpdateVisibilityPatch"] = PatchDomain.Ui,
            // 待查-1（r318）：宝藏房共享手牌"已存在就不重复加"，把原版那句 `Tried to add hand … twice!` 的纯日志噪声关掉
            ["NHandImageCollectionDuplicateAddPatch"] = PatchDomain.Ui,
            ["NInputManagerPatch"] = PatchDomain.Ui,
            // r475：读档期间吞原版热键（闸门只在「重开本房 / 原地读档」飞的时候关，平时零影响）
            ["NHotkeyManagerInputSwallowPatch"] = PatchDomain.Ui,
            ["NMerchantInventoryPatch"] = PatchDomain.Ui,
            ["NMultiplayerPlayerIntentHandlerPatch"] = PatchDomain.Ui,
            ["NMultiplayerPlayerStateReadyPatch"] = PatchDomain.Ui,
            ["NMultiplayerPlayerStatePetHpPatch"] = PatchDomain.Ui,
            // r418：金币计数器改绑前的解绑（原版 Initialize 只 += 不解绑 ⇒ 我们每次切人都累积一个处理器）
            ["NTopBarGoldInitializeRebindPatch"] = PatchDomain.Ui,
            // r427：顶栏血量同一问题的另一半（`NTopBarHp.Initialize` 也只 += 不解绑）
            ["NTopBarHpInitializeRebindPatch"] = PatchDomain.Ui,
            // r410：队友立绘血条条件常显 —— 拦「悬停结束时淡出」（纯视觉）
            ["PartyStatusKeepVisiblePatch"] = PatchDomain.Ui,
            // r427：同一血条的另一半 —— 已整条可见时不要再重播一次 `AnimateIn(FromHidden)`（闪一下）
            ["PartyStatusKeepVisibleAnimateInPatch"] = PatchDomain.Ui,
            ["NOverlayStackPatch"] = PatchDomain.Ui,
            // r283：没有球槽视觉节点的席位（战神 / 战斗中才加入的席位）跳过球的进出动画 ——
            // 否则原版 `NOrbManager.AddOrbAnim` 的 `_orbs.First(...)` 会抛，把 turn loop 打死。
            ["NOrbManagerSlotlessSeatPatch"] = PatchDomain.Ui,
            // r287：战神（临时席位）的"额外奖励"会写进存档，读档时找不到主人 ⇒ Reward.FromSerializable NRE ⇒ 读档失败。
            ["CombatRoomTemporarySeatRewardPatch"] = PatchDomain.Rewards,
            ["NOverlayStackPhantomGuardPatch"] = PatchDomain.Ui,
            ["NPauseMenuRestartRoomPatch"] = PatchDomain.Ui,
            ["NPlayerHandAddOwnerGuardPatch"] = PatchDomain.Ui,
            // r148 诊断线：手牌点击被静默忽略的原因埋点（只记录不干预）
            ["NPlayerHandClickDiagnosticPatch"] = PatchDomain.Ui,
            ["NPotionContainerPatch"] = PatchDomain.Ui,
            ["NRelicInventoryPatch"] = PatchDomain.Ui,
            ["NRemoteMouseCursorContainerPatch"] = PatchDomain.Ui,
            ["NRestSiteCharacterBubbleDiagnosticPatch"] = PatchDomain.Ui,
            ["NSettingsScreenConfigMenuPatch"] = PatchDomain.Ui,
            ["MainMenuStackRegisterWakuuConfigSubmenuPatch"] = PatchDomain.Ui,
            ["RunStackRegisterWakuuConfigSubmenuPatch"] = PatchDomain.Ui,
            ["PlatformUtilGetPlayerNamePatch"] = PatchDomain.Ui,
            // 2026-11-18 §排期 6：战斗内左侧玩家列表走的是 Raw 版入口 ⇒ 席位显示名也要拦这条
            ["PlatformUtilGetPlayerNameRawPatch"] = PatchDomain.Ui,
            // 2026-11-18 §排期 6：左侧列表名牌落盘（原版那条 Raw 调用没走我们的前缀 ⇒ 直接写名牌）
            ["NMultiplayerPlayerStateNameplatePatch"] = PatchDomain.Ui,
            // 2026-11-20 收工 ④：读档/回放面板的玩家名（会话不在 ⇒ 登记该局席位表兜底）
            ["NRunHistoryDisplayRunPatch"] = PatchDomain.Ui,
            // 0.115 适配（r461）：放弃多人局时按平台本地 id 找玩家，本地多控的伪造席位找不到 ⇒ 这局不进历史
            ["AscensionHelperDreadStreakGuardPatch"] = PatchDomain.Ui,
            ["NRestSiteRoomReadyGuardPatch"] = PatchDomain.Ui,
            ["NTreasureRoomRelicCollectionFocusGuardPatch"] = PatchDomain.Ui,
            // r297 宝箱遗物格按遗物数量补齐（原版场景只有 4 格）
            ["NTreasureRoomRelicCollectionHoldersPatch"] = PatchDomain.Ui,
            ["NTreasureRoomRelicHolderFocusGuardPatch"] = PatchDomain.Ui,
            // 自有统计角标/悬停弹窗（r69+）：奖励选牌 / 商店 / 事件
            ["StatBadgeRewardRowPatch"] = PatchDomain.Ui,
            ["StatBadgeMerchantPatch"] = PatchDomain.Ui,
            ["StatBadgeMerchantFillSlotPatch"] = PatchDomain.Ui,
            ["StatBadgeEventPatch"] = PatchDomain.Ui,
            // 结算页徽章保存兜底（r155，BUG-20）：缺角色统计条目时补建，防结算页无按钮卡死
            ["NGameOverScreenSaveBadgesToProgressPatch"] = PatchDomain.Ui,
            // 每日挑战人数面板（r156）：-/+ 调本地人数（上限 4）与切换编辑席位
            ["NDailyRunLocalCountButtonsOpenPatch"] = PatchDomain.Ui,
            ["NDailyRunLocalCountButtonsProcessPatch"] = PatchDomain.Ui,
            ["NDailyRunLocalCountButtonsClosePatch"] = PatchDomain.Ui,

            // ============ ThirdParty：第三方 mod 适配（反射字符串目标） ============
            ["IdAfterCardDrawnOwnerGuardPatch"] = PatchDomain.ThirdParty,
            ["SecondaryResourceCombatUiOwnerPatch"] = PatchDomain.ThirdParty,
            ["IdLiberationBeforeHandDrawFixPatch"] = PatchDomain.ThirdParty,
            // Co-op Bots（联机机器人）：本地回环下的商店 ACK 死锁旁路（R1）
            ["CoopBotsShopAckPatch"] = PatchDomain.ThirdParty,
            // BUG-23 方案 B：只在「我们正在为这一席自动化」的窗口内，让第三方把该席位当同机玩家
            // （原版调用方语义不动 ⇒ 前台视觉那类风险面限制在第三方代码里）
            ["LocalContextThirdPartyIsMePatch"] = PatchDomain.ThirdParty,
            // r330 性能：CombatState 的 Creatures/PlayerCreatures/Players 原版每次访问都 Concat+ToList，
            // 而 hook 分发对每个订阅者都取一次 ⇒ 12 席时占满主线程（dotnet-trace 实测 58.6%）。
            // 做「一帧一缓存 + 生物变动事件失效」，属战斗流程节流 ⇒ Combat 组。
            ["CombatStateListCachePatch"] = PatchDomain.Combat,
        };

    /// <summary>
    /// 分组容错开关（回滚预案，实施方案 2.3）：true=分组 ApplyPatches（默认，Core 失败即停、其余组降级）；
    /// false=整体关闭分组容错，回到旧 PatchAll 直跑（单补丁失败仍会中断后续全部补丁）。
    /// 修改后重新构建部署即可。
    /// </summary>
    internal static readonly bool UseGroupedPatchAll = true;

    /// <summary>组应用顺序：Core 最先（失败即停），其余按故障域稳定顺序。</summary>
    internal static readonly PatchDomain[] ApplyOrder =
    {
        PatchDomain.Core,
        PatchDomain.Lobby,
        PatchDomain.Combat,
        PatchDomain.Rewards,
        PatchDomain.Wakuu,
        PatchDomain.Ui,
        PatchDomain.ThirdParty,
    };

    /// <summary>
    /// 解析补丁类型的域：自身未登记时沿 DeclaringType 向上继承容器域；均未命中返回 null。
    /// 容器类（如 LocalPlayerLimitNetworkPatch）登记一次，其嵌套补丁类自动继承。
    /// </summary>
    internal static PatchDomain? ResolveFor(Type patchType)
    {
        for (Type? current = patchType; current != null; current = current.DeclaringType)
        {
            if (ByTypeName.TryGetValue(current.Name, out PatchDomain domain))
            {
                return domain;
            }
        }

        return null;
    }
}

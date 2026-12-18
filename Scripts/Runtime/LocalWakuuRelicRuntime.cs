using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using LocalMultiControl.Scripts.Models.Relics;
using LocalMultiControl.Scripts.Runtime.PureLogic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Runs;
using Godot;

namespace LocalMultiControl.Scripts.Runtime;

internal static class LocalWakuuRelicRuntime
{
    // 出牌上限口径收进纯逻辑 <see cref="WakuuAutoplaySeatPolicy"/>（含"临时席位=战神也算全量出牌"），
    // 这里只留别名以免改动面扩大。
    private const int MaxCardsToPlay = WakuuAutoplaySeatPolicy.MaxCardsDefault;

    // 瓦库形态 / 战神"打光所有手牌"模式的硬护栏上限：正常牌组远达不到，只为防御异常效果导致的死循环。
    private const int MaxCardsToPlayForm = WakuuAutoplaySeatPolicy.MaxCardsFull;

    /// <summary>
    /// 「模组自己收口后被放行」的日志去重（r124）：键 = `{回合}:{玩家}`。
    /// 这条行为是用户 2026-09-13 明确要求保留的（BUG-10 的 r123 收敛），且**很难自然复现**，
    /// 所以留一条 INFO 便于实机确认它真的放行了。
    /// </summary>
    private static readonly HashSet<string> _modEndExemptionLogged = new();

    private const long WatchdogRestartCooldownMs = 300L;

    /// <summary>
    /// r325：一条"在飞"的看门狗记账最多被信任多久。
    ///
    /// **为什么需要**：战斗结束时还停在出牌 await 上的循环**永远不会返回**（`finally` 不执行）
    /// ⇒ 它的记账键永远留在 <see cref="_watchdogInFlight"/> 里。旧键是 `回合:席位`，而每场战斗
    /// 的回合号都从 1 重来 ⇒ 新战斗的键直接撞上，那一席**整局不再被调度**（2026-10-28 实机：
    /// 11 个瓦库里有 8 个从第 3 场战斗起不出牌，`门-看门狗调度统计` 全窗 `watchdog-in-flight`，
    /// 而它们其实活着、有手牌有能量）。键改成带战斗 ID 后不会再跨战斗撞车，但**同一场战斗内**
    /// 卡死仍需兜底 —— 超时即视为死循环，放行重试（并 warn 一次）。
    /// 阈值取 180s：最慢的实测单张 46s、整轮 pass 98s，正常循环不该在飞这么久。
    /// </summary>
    private const long WatchdogStuckInFlightMs = 180_000L;

    private static readonly Dictionary<string, long> _watchdogLastRunAt = new();
    private static readonly HashSet<string> _watchdogInFlight = new();

    /// <summary>每条在飞记账的**开始时刻**（毫秒），用于 <see cref="WatchdogStuckInFlightMs"/> 超时判定。</summary>
    private static readonly Dictionary<string, long> _watchdogStartedAtMs = new();

    /// <summary>超时放行过的键（每个键只 warn 一次，避免每帧刷屏）。</summary>
    private static readonly HashSet<string> _watchdogStuckWarned = new();

    /// <summary>当前记账命名空间（= 战斗 ID；换战斗时整体清账，见 <see cref="HostedWatchdogKey"/>）。</summary>
    private static int _watchdogNamespace = int.MinValue;
    // r83：托管遗物缺失兜底的去重集合（每个玩家每次运行只 WARN 一次 / 只调度补发一次）。
    private static readonly HashSet<ulong> _takeoverRelicMissingWarned = new();
    private static readonly HashSet<ulong> _takeoverRelicRestoreScheduled = new();
    // r477：**可换代闸门盒**。原来是一个静态只读 SemaphoreSlim —— 战神出牌途中战斗结束时
    // 出牌循环的 finally 永不执行 ⇒ 闸门被死任务永久占住；换战斗复位只清了租约账本没动闸门 ⇒
    // 下一场战神轮到自己时死等（2026-12-15 实机待查-20）。现在复位时换代作废旧闸门 + 等待带探针/超时放行。
    private static readonly SelectorScopeGateBox _selectorScopeGate = new();

    /// <summary>
    /// 已入队、还没跑完的瓦库出牌动作（key = 玩家 NetId；每个瓦库同一时刻最多一个，逐张 await）。
    ///
    /// 并发出牌档（方案 D 第二步）下，真人点出的牌按全局 action ID 必然排在**所有已入队的瓦库动作之后**，
    /// 于是真人要白等两三张瓦库牌。这里把在排队的动作登记下来，供
    /// <see cref="YieldPendingQueuePlaysToHuman"/> 在真人出牌瞬间撤掉它们（让真人插队）。
    /// </summary>
    private static readonly Dictionary<ulong, PlayCardAction> _pendingQueuePlays = new();

    /// <summary>
    /// r324 探针：已入队的托管出牌**真正开始执行**的时间戳（key = 玩家 NetId，毫秒）。
    ///
    /// 由 `CardPlayVisualsSkipPatch` 在 <c>CardModel.OnPlayWrapper</c> 前缀里回填
    /// （那一刻 = 动作泵轮到它、执行开始）。配合入队时间戳就能把每张牌拆成
    /// 「等泵（排队）」与「执行（这张牌本身要跑多少帧）」两段 —— 判读"一回合几十秒"
    /// 到底是排队问题还是帧率问题，只看这一对数。表是按席位分槽的，天然不会互相覆盖。
    /// </summary>
    private static readonly Dictionary<ulong, long> _pendingPlayExecStartMs = new();
    // 0.113：选择器栈从 `CardSelectCmd._selectorStack`（全局单栈）搬到 `CardSelectorStack._selectorStacks`
    // （按玩家槽位分栈），反射面统一收进 WakuuSelectorStackAccess，这里不再自己持有 FieldInfo。
    //
    // r358：**不再用裸计数器**。出牌循环永久卡在 await 上时 `finally` 永不执行 ⇒ 计数只增不减，
    // 而换战斗/退局又不重置它 ⇒ 之后整进程里非并发档席位（战神）永远被 `selector-scope-busy` 挡回
    // （2026-11-15 实机 = 真人「结束回合」完全没反应的真凶之一，见 SelectorScopeLeaseBook 的注释）。
    private static readonly SelectorScopeLeaseBook _selectorScopeLeases = new();

    /// <summary>
    /// 一条作用域租约算"已死"的年龄阈值（毫秒）。正常出牌循环实测 2~5 秒内收尾（10 战神局最坏 ~4 秒），
    /// 超过 60 秒的一定是永远不会返回的任务 ⇒ 让它的租约失效，别再挡住别的席位。
    /// </summary>
    private const long SelectorScopeStaleMs = 60_000L;

    /// <summary>
    /// 改进-2 / B1：回合开始 hook 登记「该瓦库本回合要出牌」的时间戳（key = `round:netId`）。
    /// 出牌实际由 tick 驱动的看门狗在 PlayPhase 内完成，这里用于量化
    /// 「回合开始 → 出牌启动」的交接延迟；同时在重置托管状态时清空。
    /// </summary>
    private static readonly Dictionary<string, ulong> _turnStartIntentAtMs = new();

    public readonly struct SelectorStackSnapshot
    {
        public SelectorStackSnapshot(int count, string topType, bool allVakuuSelectors)
        {
            Count = count;
            TopType = topType;
            AllVakuuSelectors = allVakuuSelectors;
        }

        public int Count { get; }

        public string TopType { get; }

        public bool AllVakuuSelectors { get; }
    }

    /// <summary>
    /// r332（2026-10-31 采样）：`ModelDb.GetId&lt;T&gt;()` **每次调用**都会走
    /// `ModelId.SlugifyCategory` → `StringHelper.Slugify` → `Regex.Replace`（正则执行 + 分配）。
    ///
    /// 采样里主线程 **30.2%** 自耗时在 `System.Text.StructListBuilder.GrowAndAdd`（正则内部），
    /// 调用链 = `CombatState.IterateHookListeners → figure_Saya.Filter → Koishi.Filter
    /// → PowerModel.get_IsVisible → LocalContext.IsMe → 我们的 IsMe Postfix
    /// → IsVakuuFormMode → TryGetWakuuFormRelic → ModelDb.GetId → Slugify`。
    /// 也就是说：第三方**每秒上万次**问 `IsMe`，把一个"类型 → Id"的**编译期常量**放大成了帧时间主项。
    ///
    /// 类型与 Id 的映射恒定不变 ⇒ 缓存一次（顺带把第三方给 `ModelDb.GetId` 打的那层 Harmony 补丁
    /// 从热路径里摘出去，只在初始化时触发一次）。
    /// ⚠ 以后再有 `ModelDb.GetId&lt;T&gt;()` 出现在"每秒会被调上万次"的判据里，一律先缓存成静态字段。
    /// </summary>
    private static readonly ModelId WakuuStarterRelicId = ModelDb.GetId<LocalWakuuStarterRelic>();

    /// <inheritdoc cref="WakuuStarterRelicId"/>
    private static readonly ModelId WakuuFormRelicId = ModelDb.GetId<LocalWakuuFormRelic>();

    public static LocalWakuuStarterRelic? TryGetWakuuRelic(Player player)
    {
        return player.GetRelicById(WakuuStarterRelicId) as LocalWakuuStarterRelic;
    }

    public static LocalWakuuFormRelic? TryGetWakuuFormRelic(Player player)
    {
        return player.GetRelicById(WakuuFormRelicId) as LocalWakuuFormRelic;
    }

    /// <summary>瓦库接管遗物 = 旧的"永久低语耳环"或新的【瓦库形态】任一。</summary>
    public static RelicModel? TryGetTakeoverRelic(Player player)
    {
        return (RelicModel?)TryGetWakuuRelic(player) ?? TryGetWakuuFormRelic(player);
    }

    /// <summary>
    /// 该角色是否处于瓦库形态新模式（总开关开启 且 持有形态遗物）。
    /// 遗物缺失时按瓦库名单兜底（见 <see cref="IsTakeoverPlayerFallback"/>）。
    /// </summary>
    public static bool IsVakuuFormMode(Player player)
    {
        if (!LocalWakuuAutopilotConfig.UseVakuuForm)
        {
            return false;
        }

        return TryGetWakuuFormRelic(player) != null || IsTakeoverPlayerFallback(player);
    }

    /// <summary>
    /// 按 NetId 判断是否处于瓦库形态模式。用于选牌入口等只有 NetId 的场景；
    /// 找不到玩家模型时按 false 处理（宁可走正常 UI 也不误伤）。
    /// </summary>
    public static bool IsVakuuFormModeById(ulong netId)
    {
        if (!LocalWakuuAutopilotConfig.UseVakuuForm)
        {
            return false;
        }

        try
        {
            Player? player = RunManager.Instance.DebugOnlyGetState()?.GetPlayer(netId);
            return player != null && (TryGetWakuuFormRelic(player) != null || IsTakeoverPlayerFallback(player));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 视角策略判定（改进-2 / Phase 0）：是否抑制这次为瓦库形态角色切换前台的动作。
    /// 判定口径全部收敛到纯函数 <see cref="WakuuViewPolicy"/>（档位 × 触发场景），
    /// 调用方必须传入与自己语义一致的 <see cref="WakuuViewTrigger"/>。
    /// </summary>
    public static bool ShouldSuppressForegroundSwitch(
        Player? player,
        WakuuViewTrigger trigger,
        bool willAutoAnswerOverride = false)
    {
        if (player == null || !LocalSelfCoopContext.IsEnabled)
        {
            return false;
        }

        // 只有「作用域外真人交互选牌」这一条需要判断"会不会被自动作答"（其余场景该参数无意义）：
        // ① 调用方已判定会被自动作答（作用域外自动作答入口，见 CardSelectWakuuTurnStartAutoAnswerPatch）；
        // ② 该玩家栈上已有选择器（瓦库自动出牌作用域内）。
        // 0.113：栈按玩家拆分 ⇒ 问该玩家自己的栈（结构外成员返回 null）。
        bool willAutoAnswer = trigger == WakuuViewTrigger.HumanInteractionChoice
            && (willAutoAnswerOverride || WakuuSelectorStackAccess.GetTop(player) != null);

        return WakuuViewPolicy.ShouldSuppressSwitch(
            LocalWakuuAutopilotConfig.ViewMode,
            LocalWakuuAutopilotConfig.BackgroundMode,
            trigger,
            IsVakuuFormMode(player),
            willAutoAnswer);
    }

    /// <summary>
    /// 兼容重载（旧布尔语义）：仅供「按有无全局选择器兜底」的老调用点使用。
    /// true = 作用域外真人交互选牌兜底（<see cref="WakuuViewTrigger.HumanInteractionChoice"/>）；
    /// false = 常规出牌路径（<see cref="WakuuViewTrigger.ReactivePlay"/>）。
    /// 新代码请直接用 <see cref="WakuuViewTrigger"/> 重载，语义更明确。
    /// </summary>
    public static bool ShouldSuppressForegroundSwitch(Player? player, bool onlyWhenSelectorActive)
    {
        return ShouldSuppressForegroundSwitch(
            player,
            onlyWhenSelectorActive ? WakuuViewTrigger.HumanInteractionChoice : WakuuViewTrigger.ReactivePlay);
    }

    /// <summary>
    /// 该角色是否「后台托管中的瓦库形态角色」——**与视角档位无关**的客观判定。
    /// 供安全网候选甄别、大脑 <c>isBackground</c> 提示等场合使用：
    /// 视角档位只决定「要不要切前台」，不改变「这个角色确实是后台托管的瓦库」这一事实。
    /// </summary>
    /// <summary>
    /// 运行是否已进入「清理 / 已结束」阶段 —— 此时自动出牌异步链里抛出的异常属**预期中止**
    /// （游戏状态已被 <c>RunManager.CleanUp</c> 拆掉），不该报 WARN 也不该上抛。
    /// 判定口径见纯函数 <see cref="WakuuTeardownPolicy"/>。
    /// </summary>
    public static bool IsRunTeardown()
    {
        try
        {
            RunState? runState = RunManager.Instance.DebugOnlyGetState();
            return WakuuTeardownPolicy.ShouldTreatAsExpectedAbort(
                RunManager.Instance.IsInProgress,
                runState != null);
        }
        catch
        {
            // 连 RunManager 都读不动了 = 一定在清理/退出过程里。
            return true;
        }
    }

    public static bool IsBackgroundHostedWakuu(Player? player)
    {
        if (player == null || !LocalSelfCoopContext.IsEnabled)
        {
            return false;
        }

        return LocalWakuuAutopilotConfig.BackgroundMode && IsVakuuFormMode(player);
    }

    /// <summary>
    /// 该角色是否被瓦库托管（持有接管遗物；遗物缺失时按瓦库名单兜底）。
    /// </summary>
    public static bool HasWakuuRelic(Player player)
    {
        return TryGetTakeoverRelic(player) != null || IsTakeoverPlayerFallback(player);
    }

    /// <summary>
    /// 该席位是否由**托管链**自动出牌（Phase 3 R11 起）：持有接管遗物，**或**是临时席位（战神）。
    ///
    /// 为什么不能只判遗物：战神刻意**不持有**瓦库遗物（挂上去会带上"回合开始接管前台 / 加能量"等副作用，
    /// 见设计文档 §5.2 / R4 的"不推荐"口径），所以判据必须显式认临时席位。
    /// 与 <see cref="HasWakuuRelic"/> 的区别 = 后者是"瓦库形态"语义（含遗物缺失兜底），
    /// 本方法只回答"托管出牌链要不要驱动它"。
    /// </summary>
    public static bool IsAutoplayHosted(Player? player)
    {
        if (player == null)
        {
            return false;
        }

        return WakuuAutoplaySeatPolicy.ShouldAutoplay(
            TryGetTakeoverRelic(player) != null,
            LocalSelfCoopContext.IsTemporarySeat(player.NetId));
    }

    /// <summary>
    /// 该席位出牌时是否**跳过卡牌堆演出**：瓦库形态 **或临时席位（战神）**。
    ///
    /// 为什么与 <see cref="IsVakuuFormMode"/> 分开：后者是"瓦库形态身份"（遗物 + 开关），
    /// 被选牌 / 奖励 / 事件等一大批自动作答入口复用 —— **不能**为了让战神跳过演出而顺手扩大那些口子。
    ///
    /// ⚠ **不要**拿它去决定"走队列还是 inline"！r251~r252 实机证明了战神**只能走 inline**
    /// （队列档缺两层开战期登记：`ActionQueueSet` 的动作队列、`NetCombatCardDb` 的卡牌 id）
    /// ⇒ 三处 `WakuuPlayQueuePolicy.DecidePath` 仍用 `IsVakuuFormMode`；
    /// "不钉 `LocalContext`"改由 `RunWatchdogAsync` 里对临时席位**单独短路**负责。
    /// 本判据现在只喂 `WakuuPlaySpeedPolicy`（inline 的 `skipCardPileVisuals` 形参）
    /// 与 `CardPlayVisualsSkipPatch`（队列路径的强制跳过）。
    /// </summary>
    public static bool UsesHostedPlayPath(Player? player)
    {
        if (player == null)
        {
            return false;
        }

        return WakuuAutoplaySeatPolicy.UsesHostedPlayPath(
            IsVakuuFormMode(player),
            LocalSelfCoopContext.IsTemporarySeat(player.NetId));
    }

    /// <summary>
    /// 托管判据兜底（r83）：托管遗物被第三方效果移除后仍按瓦库名单维持托管，并补发一次遗物。
    ///
    /// 实证案例：TouhouAncients【无底之胃】"吞噬初始遗物与先古遗物以外的全部遗物"
    /// 会把【瓦库形态】吃掉，纯"持有遗物"判据会让瓦库当场停摆。
    /// 兜底后托管不中断，同时调度一次补发以恢复 +1 能量与遗物栏显示
    /// （补发走 <see cref="LocalMultiControlRuntime.GrantWakuuRelicsAsync"/>，已有则跳过）。
    /// </summary>
    private static bool IsTakeoverPlayerFallback(Player? player)
    {
        if (!LocalWakuuAutopilotConfig.KeepWakuuFormRelic)
        {
            return false;
        }

        if (player == null || !LocalSelfCoopContext.IsEnabled)
        {
            return false;
        }

        if (!LocalSelfCoopContext.IsWakuuEnabled(player.NetId))
        {
            return false;
        }

        if (_takeoverRelicMissingWarned.Add(player.NetId))
        {
            LocalMultiControlLogger.Warn(
                $"检测到瓦库托管遗物缺失（多半被第三方效果移除），按瓦库名单继续托管: player={player.NetId}");
        }

        if (_takeoverRelicRestoreScheduled.Add(player.NetId) && player.RunState is RunState runState)
        {
            TaskHelper.RunSafely(LocalMultiControlRuntime.GrantWakuuRelicsAsync(runState));
        }

        return true;
    }

    /// <summary>开局/读档时重置托管遗物兜底状态（重新武装 WARN 与补发调度）。</summary>
    public static void ResetTakeoverFallbackState()
    {
        _takeoverRelicMissingWarned.Clear();
        _takeoverRelicRestoreScheduled.Clear();
        _turnStartIntentAtMs.Clear();
        // 并发出牌档的在飞动作登记表：跨局不留残（正常路径每个动作的 finally 都会摘掉自己）。
        _pendingQueuePlays.Clear();
        _pendingPlayExecStartMs.Clear();
        // r262：出牌抛异常的"别让托管打"名单按**局**清（换局/读档重新试）。
        _unplayableByHostedCardEntries.Clear();
        // r263：本回合"需要目标却解析不到目标"的分槽名单（按席位）也一起清（战斗内回合号换局后无意义）。
        _missingTargetSkipSlots.Clear();
        // r325：看门狗记账（在飞/冷却/开始时刻/超时告警去重）按**局**清 —— 换局、读档都从干净状态开始。
        _watchdogInFlight.Clear();
        _watchdogLastRunAt.Clear();
        _watchdogStartedAtMs.Clear();
        _watchdogStuckWarned.Clear();
        _watchdogNamespace = int.MinValue;
    }

    /// <summary>
    /// 回合开始触发（改进-2 / B1 修正版）：**只做回合开始相位该做的事**——用药、视角、遗物闪光、
    /// 登记"该瓦库本回合要出牌"的意图，然后立即返回；**出牌一律交给看门狗**
    /// （tick 驱动，经 <see cref="TryScheduleWatchdog"/> → <see cref="RunWatchdogAsync"/> →
    /// <see cref="ExecuteBeforePlayPhaseStartAsync"/>）。
    ///
    /// **为什么把出牌从 hook 里摘掉（实测前提修正）**：原实现在
    /// <c>RelicModel.AfterAutoPrePlayPhaseEnteredLate</c> 里直接 await 整串出牌，但该 hook 触发时
    /// <c>ActionQueueSynchronizer.CombatState</c> **还不是 PlayPhase** —— 原版要等**所有玩家**的
    /// AutoPrePlay 都跑完才 `SetCombatState(PlayPhase)`（sts2src `CombatManager.cs:814-835`），
    /// 而 <see cref="TryGetAutoplayUnsafeReason"/> 第一项就要求 PlayPhase。
    /// 所以那段出牌循环**必然在第一次判断就熔断**（`reason=sync-NotPlayPhase`、`played=0`）：
    /// 一张牌都出不了，却每回合每瓦库白占一次选择器闸门、压/弹一次选择器作用域、
    /// 并刷出「瓦库自动出牌已熔断跳过本次执行」的 WARN 噪声（历史日志里被当成"设计内噪声"）。
    /// 摘掉后出牌只剩一条路径（看门狗），日志干净、少一次闸门与反射探针往返，**行为不变**。
    /// </summary>
    public static async Task HandleTurnStartHookAsync(
        RelicModel relic,
        PlayerChoiceContext choiceContext,
        Player player)
    {
        if (!LocalSelfCoopContext.IsEnabled || player != relic.Owner)
        {
            return;
        }

        ICombatState? combatState = player.Creature.CombatState;
        if (combatState == null || CombatManager.Instance.IsOverOrEnding)
        {
            return;
        }

        ulong hookStartTick = Time.GetTicksMsec();

        // Phase 2.5：战斗内自动用药水（独立开关默认关；果汁另有"到手即喝"链路，见 PotionProcuredAutoDrinkPatch）。
        // 保持原相位与顺序（回合开始 → 出牌前），只把它留在 hook 里（本方法唯一的 await 点）。
        if (LocalWakuuAutopilotConfig.AutoUsePotions && IsVakuuFormMode(player))
        {
            await LocalWakuuPotionAutoUse.UseEligiblePotionsInCombatAsync(
                relic, player, choiceContext, combatState, WakuuPotionPhase.StartOfTurn);
        }

        // r263：托管口径（见 HasHostedPlayableCards）—— 手上只剩"托管打不了"的牌，等同于没牌可出。
        if (!HasHostedPlayableCards(relic.Owner, combatState.RoundNumber))
        {
            // 没牌可出：回合结束判定也要做（格挡/免伤等防御类药水的时机）。
            // 此时不会有看门狗（它要求"手上有可出牌"），所以这里是这类药水的唯一时机。
            if (LocalWakuuAutopilotConfig.AutoUsePotions && IsVakuuFormMode(player))
            {
                await LocalWakuuPotionAutoUse.UseEligiblePotionsInCombatAsync(
                    relic, player, choiceContext, combatState, WakuuPotionPhase.EndOfTurn);
            }

            return;
        }

        EnsureWakuuPerspective(player, "turn-start-hook");
        relic.Flash();

        string intentKey = $"{combatState.RoundNumber}:{player.NetId}";
        PruneTurnStartIntents(combatState.RoundNumber);
        _turnStartIntentAtMs[intentKey] = Time.GetTicksMsec();

        LocalMultiControlLogger.Info(
            $"瓦库回合开始已登记出牌意图（B1，出牌交由看门狗）: player={player.NetId}, "
            + $"round={combatState.RoundNumber}, hookMs={Time.GetTicksMsec() - hookStartTick}");
    }

    /// <summary>只保留当前回合的意图记录，避免跨回合残留。</summary>
    private static void PruneTurnStartIntents(int currentRound)
    {
        if (_turnStartIntentAtMs.Count == 0)
        {
            return;
        }

        string prefix = $"{currentRound}:";
        List<string> stale = _turnStartIntentAtMs.Keys.Where((key) => !key.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        foreach (string key in stale)
        {
            _turnStartIntentAtMs.Remove(key);
        }

        // 同口径清理放行日志的去重键，避免跨回合/跨战斗残留。
        foreach (string key in _modEndExemptionLogged.Where((key) => !key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _modEndExemptionLogged.Remove(key);
        }

        foreach (string key in _missingEnemiesLogged.Where((key) => !key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _missingEnemiesLogged.Remove(key);
        }

        foreach (string key in _intangibleRoundLogged.Where((key) => !key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _intangibleRoundLogged.Remove(key);
        }

        foreach (string key in _hostedZeroPlayLogged.Where((key) => !key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _hostedZeroPlayLogged.Remove(key);
        }

        foreach (string key in _noArrowSkipLogged.Where((key) => !key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _noArrowSkipLogged.Remove(key);
        }

        foreach (string key in _killBonusHoldLogged.Where((key) => !key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _killBonusHoldLogged.Remove(key);
        }

        foreach (string key in _zeroXCostSkipLogged.Where((key) => !key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _zeroXCostSkipLogged.Remove(key);
        }

        foreach (string key in _emptyPileSkipLogged.Where((key) => !key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _emptyPileSkipLogged.Remove(key);
        }

        foreach (string key in _conditionalBlankSkipLogged.Where((key) => !key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _conditionalBlankSkipLogged.Remove(key);
        }

        foreach (string key in _reservedKillSkipLogged.Where((key) => !key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _reservedKillSkipLogged.Remove(key);
        }
    }

    /// <summary>
    /// 改进-2 / Phase 2 的**唯一出牌实现**（B1 起只由看门狗在 PlayPhase 内调用；
    /// 回合开始 hook 不再调用它，原因见 <see cref="HandleTurnStartHookAsync"/>）。
    /// </summary>
    public static async Task ExecuteBeforePlayPhaseStartAsync(
        RelicModel? relic,
        PlayerChoiceContext choiceContext,
        Player player)
    {
        if (!LocalSelfCoopContext.IsEnabled || (relic != null && player != relic.Owner))
        {
            return;
        }

        // Phase 3（R11）：战神（临时席位）没有接管遗物 ⇒ 一律以**出牌者本人**为 owner
        // （遗物在这个方法里只当"入口 / 视觉源"，所有取数都该走玩家自己）。
        Player owner = relic?.Owner ?? player;

        ICombatState? combatState = player.Creature.CombatState;
        if (combatState == null || CombatManager.Instance.IsOverOrEnding)
        {
            return;
        }

        // Phase 2.5：战斗内自动用药水（独立开关默认关；果汁另有"到手即喝"链路，见
        // PotionProcuredAutoDrinkPatch）。回合开始相位放在出牌循环之前、无牌可出的早退之前——
        // 没牌可出的回合同样可能需要喝药。消费即去重，看门狗重复进入为无害空转。
        if (LocalWakuuAutopilotConfig.AutoUsePotions && IsVakuuFormMode(player))
        {
            await LocalWakuuPotionAutoUse.UseEligiblePotionsInCombatAsync(
                relic, player, choiceContext, combatState, WakuuPotionPhase.StartOfTurn);
        }

        // r263：这里的"能不能出"必须用**托管口径** —— 一张"数据上能打、托管一打就卡"的牌
        // （需要目标却没目标 / 效果内部抛异常）不算可出牌，否则会白进一次作用域、再撞同一个坑。
        if (!HasHostedPlayableCards(owner, combatState.RoundNumber))
        {
            // 没牌可出：回合结束判定也要做（格挡/免伤等防御类药水的时机）
            if (LocalWakuuAutopilotConfig.AutoUsePotions && IsVakuuFormMode(player))
            {
                await LocalWakuuPotionAutoUse.UseEligiblePotionsInCombatAsync(
                    relic, player, choiceContext, combatState, WakuuPotionPhase.EndOfTurn);
            }

            return;
        }

        EnsureWakuuPerspective(player, "before-play-phase");
        relic?.Flash();

        // Phase 3：战神（临时席位）也按"全量出牌"（否则先古那把牌打不完 ⇒ 档位强度体现不出来）。
        bool formFullPlay = WakuuAutoplaySeatPolicy.UsesFullPlayLimit(
            IsVakuuFormMode(player),
            LocalSelfCoopContext.IsTemporarySeat(player.NetId),
            LocalWakuuAutopilotConfig.PlayAllCards);
        int maxCardsThisTurn = WakuuAutoplaySeatPolicy.ResolveMaxCardsPerTurn(formFullPlay);
        if (formFullPlay)
        {
            LocalMultiControlLogger.Info(
                $"全量出牌模式（瓦库形态/战神）: player={player.NetId}, round={combatState.RoundNumber}, cap={maxCardsThisTurn}");
        }

        bool reachedPlayLimit;
        int cardsPlayed;
        // r263：**真打出去**的张数（只用于"要不要播收尾台词"）。`cardsPlayed` 是循环迭代数，
        // 会把"放弃一张无目标牌"这种没出牌的一轮也算进去 ⇒ 战神会在什么都没打的情况下说台词
        // （用户现象原话"2 个战神一直「唔」"）。这里让台词只在真有牌落地时播。
        int playsSucceeded = 0;
        // r477：闸门票据（并发档 / 超时放行时为"未持有"票据，finally 里 Release 为空操作）。
        SelectorScopeGateBox.Ticket gateTicket = SelectorScopeGateBox.Ticket.NotHeld();
        // r422 诊断：本次循环是不是被"相位不安全"闸门拦下的（拦下时已有自己的锚点，不再报判据不一致）。
        bool haltedByGuard = false;
        // 改进-2 / 方案 D：路径在整轮里是常量（只由开关/场景决定），所以在进作用域之前就定下来。
        // 第二步（并发出牌档）正是靠它决定「要不要抢全局闸门」，见 WakuuPlayQueuePolicy。
        WakuuPlayPath playPath = WakuuPlayQueuePolicy.DecidePath(
            LocalWakuuAutopilotConfig.WakuuPlayQueue,
            LocalSelfCoopContext.IsEnabled,
            IsVakuuFormMode(player));
        bool overlapping = WakuuPlayQueuePolicy.IsOverlappingQueuePlay(
            playPath, LocalWakuuAutopilotConfig.WakuuPlayOverlap);
        ulong enterTick = Time.GetTicksMsec();
        ulong gateWaitStartTick = Time.GetTicksMsec();
        if (overlapping)
        {
            // 方案 D 第二步：出牌已入该瓦库自己的动作队列，等选择时该队列会被 `GetReadyAction` 跳过，
            // 其他瓦库与真人照常出牌（多人模式的真实语义）。此时再抢全局 1 槽闸门反而把这份语义挡回去。
            LocalMultiControlLogger.Info(
                $"瓦库并发出牌：跳过全局选择器闸门（方案 D 第二步）: player={player.NetId}, round={combatState.RoundNumber}, source={choiceContext.GetType().Name}, inFlight={SelectorScopeInFlight()}");
        }
        else
        {
            LocalMultiControlLogger.Info(
                $"瓦库选择器闸门等待: player={player.NetId}, round={combatState.RoundNumber}, source={choiceContext.GetType().Name}, inFlight={SelectorScopeInFlight()}");
            gateTicket = await _selectorScopeGate.EnterAsync(
                () => (long)Time.GetTicksMsec(),
                waitedMs => LocalMultiControlLogger.Warn(
                    $"瓦库选择器闸门疑似死等: player={player.NetId}, round={combatState.RoundNumber}, waitedMs={waitedMs}, inFlight={SelectorScopeInFlight()}"));
            if (gateTicket.TimedOut)
            {
                LocalMultiControlLogger.Warn(
                    $"瓦库选择器闸门超时放行（按并发档语义继续，宁可短暂重叠不可卡死）: player={player.NetId}, round={combatState.RoundNumber}, waitedMs={gateTicket.WaitMs}, timeoutMs={SelectorScopeGateBox.WaitTimeoutMs}, inFlight={SelectorScopeInFlight()}");
            }
        }

        long scopeLease = _selectorScopeLeases.Acquire((long)Time.GetTicksMsec());
        int inFlight = SelectorScopeInFlight();
        ulong gateWaitMs = Time.GetTicksMsec() - gateWaitStartTick;
        SelectorStackSnapshot gateEnterSnapshot = SnapshotSelectorStack();
        LocalMultiControlLogger.Info(
            (overlapping
                ? "瓦库出牌作用域已进入（并发档，未占全局闸门）: "
                : gateTicket.Held
                    ? "瓦库选择器闸门已进入: "
                    : "瓦库选择器闸门已进入（超时放行，未占闸门）: ")
            + $"player={player.NetId}, round={combatState.RoundNumber}, waitMs={gateWaitMs}, inFlight={inFlight}, selectorStackCount={gateEnterSnapshot.Count}, selectorStackTop={gateEnterSnapshot.TopType}");

        // r262：本次**正在尝试打出**的牌 —— 出牌抛异常时由 catch 把它记入"本局别让托管打"名单
        // （第三方卡的效果代码会抛，例如沙耶 mod「色素细胞」`Index was out of range`；见 MarkCardUnplayableByHosted）。
        CardModel? attemptedCard = null;
        int attemptedRound = 0;

        try
        {
            using (WakuuSelectorRegistry.Open(player.NetId, new LocalWakuuStrategySelector()))
            {
                SelectorStackSnapshot pushSnapshot = SnapshotSelectorStack();
                LocalMultiControlLogger.Info(
                    $"瓦库选择器作用域进入: player={player.NetId}, round={combatState.RoundNumber}, selectorStackCount={pushSnapshot.Count}, selectorStackTop={pushSnapshot.TopType}");
                // 任务 2.2：出牌循环改为向瓦库大脑要"下一步"（默认 HeuristicWakuuBrain =
                // 原「第一张可打牌 + ResolveTarget」逻辑原样搬移，行为零变化）。
                IWakuuCombatBrain brain = WakuuBrainFactory.Create();
                LogIntangibleRoundOnce(player, combatState);
                for (cardsPlayed = 0; cardsPlayed < maxCardsThisTurn; cardsPlayed++)
                {
                    if (TryGetAutoplayUnsafeReason(combatState, player, out string unsafeReason))
                    {
                        // r476：拆局 / 结算导致的不可出牌（局或战斗已经不在了）不算流程阻塞信号 ——
                        // 否则原地读档拆局后，旧循环这一轮会往新会话的台账写一条，下一秒「进局复位自检」假正例。
                        if (FlowBlockSignalPolicy.ShouldRecordAutoplaySkip(unsafeReason))
                        {
                            LocalMultiControlRuntime.RecordFlowBlockSignal(
                                "autoplay_skipped_due_to_phase",
                                unsafeReason,
                                player.NetId,
                                "wakuu-autoplay-loop",
                                combatState.RoundNumber,
                                dedupePerRoundPlayer: true);
                        }

                        LocalMultiControlLogger.Warn(
                            $"瓦库自动出牌已熔断跳过本次执行: player={player.NetId}, round={combatState.RoundNumber}, reason={unsafeReason}, played={cardsPlayed}");
                        haltedByGuard = true;
                        break;
                    }

                    // 闸门已放行 —— 此时若仍处于"模组收口被放行"状态，才真的算"收口后又拿到可出牌继续打"。
                    LogModIssuedEndExemptionOnce(player, combatState.RoundNumber);

                    if (CombatManager.Instance.IsOverOrEnding)
                    {
                        break;
                    }

                    var ctx = new WakuuDecisionContext(
                        wakuu: owner,
                        combat: combatState,
                        hand: ResolveAutoplayHand(owner, combatState.RoundNumber),
                        energy: owner.PlayerCombatState?.Energy ?? 0,
                        turnNumber: combatState.RoundNumber,
                        playedThisTurn: cardsPlayed,
                        isBackground: IsBackgroundHostedWakuu(player));

                    // r285：大脑决策的单次耗时（scored 档逐张评分 + 知识层抽样；调度调用会同步启动本循环，
                    // 所以这一段的耗时也算在「门-看门狗调度」里 —— 探针分开记，判读时才能分清是谁）。
                    long decideStart = LocalPerfProbe.Begin();
                    bool decided = brain.TryDecideNext(ctx, out WakuuPlannedAction next);
                    LocalPerfProbe.End(LocalPerfProbe.Slot.PlayLoopDecide, decideStart);

                    if (!decided
                        || next.Kind != WakuuActionKind.PlayCard
                        || next.Card == null)
                    {
                        // 无牌可出（EndTurn）或大脑拒绝决策 → 结束出牌
                        break;
                    }

                    // 评分档专用锚点（r142）：每打一张牌记一条「选了什么牌 / 打了多少分 / 目标是谁」。
                    // 只在 `vakuuBrain=scored` 时打印 —— 默认启发式档一行都不会多（保持既有日志基线不变）。
                    // 记在**执行处**而不是大脑里：`IWakuuCombatBrain` 约定"快路径必须无副作用"，日志属于副作用。
                    if (string.Equals(brain.Id, WakuuBrainModes.Scored, StringComparison.Ordinal))
                    {
                        string targetText = next.Target == null
                            ? "无"
                            : next.Target.CombatId?.ToString() ?? "有";
                        LocalMultiControlLogger.Info(
                            $"瓦库评分出牌: player={player.NetId}, round={combatState.RoundNumber}, card={next.Card.Id}, target={targetText}, {next.Reason}");
                    }

                    // 2026-12-18：两个大脑共用的【华丽收场】优先决策锚点（默认启发式档不逐张打评分日志，
                    // 所以这里单独补一条；只在真的走"华丽收场优先"时打印）。
                    if (next.Reason.Contains("grand-finale-first", StringComparison.Ordinal))
                    {
                        LocalMultiControlLogger.Info(
                            $"瓦库优先打出【华丽收场】（抽牌堆已空时抢在其它牌前面打，避免先打别的牌抽牌后打不出）: "
                            + $"player={player.NetId}, round={combatState.RoundNumber}, card={next.Card.Id.Entry}, reason={next.Reason}");
                    }

                    // 🛡 r261：**需要目标却解析不到目标 ⇒ 这张牌本回合不打**。
                    // 不这么做的话，`target=null` 会被交给原版出牌链 ⇒ 出牌流程卡住、卡面**停在屏幕中间**
                    // （2026-10-11 用户实机：猪猪 mod「抱猪」的自定义 TargetType 走 `_ => null` 分支）。
                    // 顺手把它记入"本回合不打"名单 ⇒ 不再喂给大脑（否则每轮又选中它、空转出牌配额）。
                    if (WakuuPlayQueuePolicy.ShouldAbstainForMissingTarget(next.Target == null, RequiresTarget(next.Card)))
                    {
                        bool newlyMarked = MarkSkippedForMissingTarget(player.NetId, combatState.RoundNumber, next.Card);
                        if (WakuuPlayQueuePolicy.ShouldContinuePlayLoopAfterMissingTargetAbstain(newlyMarked))
                        {
                            // 第一次记入 ⇒ 只报一条（名单按席位分槽 + 同键只记一次，r263 顺手把 r262 的 765 条噪声降下来）。
                            LocalMultiControlLogger.Warn(
                                $"瓦库放弃「需要目标但解析不到目标」的牌（本回合不再考虑它；第三方自定义 TargetType / 敌方无限血均会命中）: "
                                + $"player={player.NetId}, round={combatState.RoundNumber}, card={next.Card.Id.Entry}, "
                                + $"targetType={next.Card.TargetType}, reason={next.Reason}（真人可自己打这张）");
                            continue;
                        }

                        // 循环闸（r263 双保险）：同一张牌在本席位/本回合被**再次**选中 ⇒ 说明
                        // 「从大脑候选集里剔除」没生效（r262 实机：两个战神的**单槽**名单互相清空 ⇒
                        // 无限重选 765 次、round 卡在 3、战神永不 ready）。宁可少打这一张也不能把整回合卡死：
                        // 直接收手，让收口逻辑（TryEndIdleWarGodTurns / 看门狗）替这一席 ready。
                        LocalMultiControlLogger.Warn(
                            $"瓦库放弃「需要目标但解析不到目标」的牌**被重复选中** ⇒ 判定这一席本回合无牌可打、收手（循环闸 r263）: "
                            + $"player={player.NetId}, round={combatState.RoundNumber}, card={next.Card.Id.Entry}, played={cardsPlayed}");
                        break;
                    }

                    // r262：记下"这一张就是本次要打的牌"（出牌抛异常时 catch 会用它记名单）。
                    attemptedCard = next.Card;
                    attemptedRound = combatState.RoundNumber;

                    // 扣费归属：只有 inline AutoPlay 需要"外层先花"（它随后跳过 X 捕获）；
                    // 队列路径由 PlayCardAction 自己扣 —— 外层再花一次就是双重扣能量（方案 §12.2 ③）。
                    if (WakuuPlayQueuePolicy.NeedsExternalSpendResources(playPath))
                    {
                        await next.Card.SpendResources();
                    }

                    if (playPath == WakuuPlayPath.ActionQueue)
                    {
                        if (!await TryPlayCardViaActionQueueAsync(player, next, combatState.RoundNumber))
                        {
                            // 没能出牌（目标解析不到 / 入队后被取消）：牌留在手牌，收手交看门狗下一轮再判。
                            break;
                        }

                        playsSucceeded++;
                        continue;
                    }

                    // 改进-2 / r117：瓦库出牌加速 —— 跳过「牌飞向 Play 区 + 烟雾 VFX + 各牌堆补间」与两段固定等待
                    // （CardModel.OnPlayWrapper 内 CustomScaledWait 0.25~0.35s / 0.15~0.3s）。
                    // 多瓦库是串行的，单张牌的耗时会直接相加成整回合时长；实测每张牌 ~1.0~1.4s，跳过可省一大半。
                    // 判定见纯函数 WakuuPlaySpeedPolicy；关掉开关即恢复完整演出（观感与旧版一致）。
                    bool skipCardPileVisuals = WakuuPlaySpeedPolicy.ShouldSkipCardPileVisuals(
                        LocalWakuuAutopilotConfig.FastWakuuPlay,
                        LocalSelfCoopContext.IsEnabled,
                        UsesHostedPlayPath(player));
                    // r324 探针：就地路径（战神）没有队列，只有"执行"一段 —— 单独计时，
                    // 免得和队列路径的"等泵"混在一起把均值拉偏。
                    long inlineStart = (long)Time.GetTicksMsec();
                    await CardCmd.AutoPlay(
                        choiceContext, next.Card, next.Target, AutoPlayType.Default,
                        skipXCapture: true,
                        skipCardPileVisuals: skipCardPileVisuals);
                    long inlineMs = (long)Time.GetTicksMsec() - (long)inlineStart;
                    LocalPerfProbe.RecordHostedPlay(waitMs: 0L, execMs: inlineMs, queued: false);
                    LocalMultiControlLogger.Info(
                        $"瓦库出牌完成（就地）: player={player.NetId}, round={combatState.RoundNumber}, "
                        + $"card={next.Card.Id.Entry}, 执行={inlineMs}ms");
                    playsSucceeded++;
                }

                reachedPlayLimit = cardsPlayed >= maxCardsThisTurn;

                // r422：托管口径说有牌、这次却一张没出（且不是战斗结束 / 不是相位闸门拦下）⇒
                // 选牌判据与 HasHostedPlayableCards 分叉。上一版就是这样每毫秒空转、回合永远收不了。
                if (!haltedByGuard
                    && cardsPlayed == 0
                    && playsSucceeded == 0
                    && !CombatManager.Instance.IsOverOrEnding
                    && HasHostedPlayableCards(owner, combatState.RoundNumber))
                {
                    LogHostedZeroPlayMismatchOnce(player, combatState.RoundNumber);
                }
                if (reachedPlayLimit && formFullPlay)
                {
                    // 全量模式触到护栏上限：大概率是异常效果反复生成可出牌，记录日志便于排查。
                    LocalMultiControlLogger.Warn(
                        $"瓦库形态全量出牌触及护栏上限: player={player.NetId}, round={combatState.RoundNumber}, cap={maxCardsThisTurn}");
                }

                SelectorStackSnapshot popSnapshot = SnapshotSelectorStack();
                LocalMultiControlLogger.Info(
                    $"瓦库选择器作用域退出: player={player.NetId}, round={combatState.RoundNumber}, cardsPlayed={cardsPlayed}, reachedLimit={reachedPlayLimit}, selectorStackCount={popSnapshot.Count}, selectorStackTop={popSnapshot.TopType}");
            }
        }
        catch (Exception exception)
        {
            // 运行清理期（退出这一局/回主菜单）自动出牌作用域仍在飞 → 游戏状态已被拆掉，异常属**预期中止**：
            // 降级为 INFO 且不上抛（上抛会让看门狗再报一条失败，把一次正常退出记成两个问题）。
            if (IsRunTeardown())
            {
                LocalMultiControlLogger.Info(
                    $"瓦库自动出牌在运行清理期正常中止（预期）: player={player.NetId}, "
                    + $"round={combatState.RoundNumber}, error={exception.Message}");
                return;
            }

            // r262：出牌过程中抛异常（第三方卡效果内部最常见；2026-10-11 实机 = 沙耶 mod「色素细胞」
            // 抛 `Index was out of range`）⇒ 把这张牌记入"本局别让托管打"名单：
            // ① 不再重试（否则每次托管都空转，且每次都在出牌区留下一个卡住的卡面）；
            // ② **"卡面残留在出牌区"正是"空气牌"的来源**（牌数据还留在手牌、节点却停在 Play 区
            //    ⇒ 之后统计/合体按数据搬走它时手牌里就出现没 holder 的空位）⇒ 不再重试就不会再产生。
            // 真人不受影响（牌留在手牌，可自己打）。
            if (attemptedCard != null)
            {
                MarkCardUnplayableByHosted(player.NetId, attemptedCard, exception, attemptedRound);
                // r263：黑名单只保证"不再重试"，**不会收拾第一次尝试留下的那个卡面**
                // （r262 实机「不死之烟」黑名单生效了、卷面仍停在屏幕中间）⇒ 顺手回收出牌区残影。
                CleanupStuckPlayAreaNode(attemptedCard, "hosted-play-exception");
            }

            LocalMultiControlLogger.Warn(
                $"瓦库选择器作用域异常退出: player={player.NetId}, round={combatState.RoundNumber}, error={exception.Message}");
            throw;
        }
        finally
        {
            // inFlight 是「有出牌作用域在飞」的唯一来源（探针靠它避免误清栈），所以并发档同样要归还租约；
            // 只有真的抢到闸门才释放它（并发档从头到尾没占）。
            // r358：按**令牌**归还 —— 租约若已被"超龄剪枝 / 换战斗复位"清掉，这里是空操作，不会把计数减成负数。
            int remainInFlight = _selectorScopeLeases.Release(scopeLease);
            // r477：只归还自己占到的那一代闸门；并发档 / 超时放行 / 已被复位作废的票据均为空操作。
            gateTicket.Release();

            ulong elapsedMs = Time.GetTicksMsec() - enterTick;
            SelectorStackSnapshot releaseSnapshot = SnapshotSelectorStack();
            LocalMultiControlLogger.Info(
                (overlapping ? "瓦库出牌作用域已退出（并发档）: " : "瓦库选择器闸门已释放: ")
                + $"player={player.NetId}, round={combatState.RoundNumber}, elapsedMs={elapsedMs}, inFlight={remainInFlight}, gateHeld={gateTicket.Held}, selectorStackCount={releaseSnapshot.Count}, selectorStackTop={releaseSnapshot.TopType}");
            ProbeAndRecoverSelectorStack($"wakuu-selector-finally-{player.NetId}-{combatState.RoundNumber}", allowRecover: true);
        }

        // 出牌结束后跑药水的"回合结束前"相位：覆盖出牌过程中获得的药水（炼药 Alchemize、
        // 混沌结算产物等）以及格挡/免伤/剩能量等以回合结束为时机的规则。
        // 此时能量与手牌状态即"回合结束前"语义。
        if (LocalWakuuAutopilotConfig.AutoUsePotions && IsVakuuFormMode(player) && !CombatManager.Instance.IsOverOrEnding)
        {
            await LocalWakuuPotionAutoUse.UseEligiblePotionsInCombatAsync(
                relic, player, choiceContext, combatState, WakuuPotionPhase.EndOfTurn);
        }

        // r263：台词只在**真有牌落地**时播（`cardsPlayed` 会把"放弃一张无目标牌"的空转算进去
        // ⇒ 战神什么都没打也会「唔」一声，即用户看到的"2 个战神一直「唔」"）。
        if (playsSucceeded <= 0)
        {
            return;
        }

        TalkCmd.Play(ResolveAutoplayLine(player, reachedPlayLimit), owner.Creature, VfxColor.Purple);
    }

    /// <summary>
    /// 出牌收尾台词（R11）：战神（临时席位）按席位分流到自定义台词「唔」，其余沿用低语耳环原台词。
    /// 2026-12-15 用户追加：带【哀】buff 的四权之神分身**单独失语**，只说「…」（按 NetId 查登记里的 buff，
    /// 其余三只分身 / 战灵 / 白板分身仍说「唔」）。
    ///
    /// ⚠ 台词键必须已注入本地化表（见 <see cref="LocalWakuuHellwarLocalization"/> /
    /// <see cref="LocalWakuuFourElementsLocalization"/>）：<c>LocString</c> 缺键会抛
    /// <c>LocException</c>，而这一行**不在任何 try/catch 内**（冒穿会让看门狗记一条"重启失败"噪声）。
    /// 所以用 <see cref="LocString.Exists"/> 兜底回落到原台词。
    /// </summary>
    private static LocString ResolveAutoplayLine(Player player, bool reachedPlayLimit)
    {
        if (LocalSelfCoopContext.IsTemporarySeat(player.NetId))
        {
            if (FourElementsCloneFactory.IsSorrowClone(player.NetId)
                && LocString.Exists(
                    LocalWakuuFourElementsLocalization.RelicsTable,
                    LocalWakuuFourElementsLocalization.SorrowLineKey))
            {
                return new LocString(
                    LocalWakuuFourElementsLocalization.RelicsTable,
                    LocalWakuuFourElementsLocalization.SorrowLineKey);
            }

            if (LocString.Exists(LocalWakuuHellwarLocalization.RelicsTable, LocalWakuuHellwarLocalization.WarGodLineKey))
            {
                return new LocString(LocalWakuuHellwarLocalization.RelicsTable, LocalWakuuHellwarLocalization.WarGodLineKey);
            }
        }

        return reachedPlayLimit
            ? new LocString("relics", "WHISPERING_EARRING.warning")
            : new LocString("relics", "WHISPERING_EARRING.approval");
    }

    /// <summary>「瓦库手牌里混进了别人的牌」这条 WARN 的限流键（席位 + 回合）。</summary>
    private static ulong _foreignHandWarnPlayerId;

    /// <summary>见 <see cref="_foreignHandWarnPlayerId"/>。</summary>
    private static int _foreignHandWarnRound = -1;

    /// <summary>
    /// 一个席位在本回合"需要目标但大脑解析不到目标"因此不打的牌（r263：按**席位分槽**，见
    /// <see cref="_missingTargetSkipSlots"/>）。
    /// </summary>
    private sealed class MissingTargetSkipSlot
    {
        /// <summary>本槽记录对应的回合号；与当前回合不同 = 这是一份过期记录（懒清理）。</summary>
        public int Round = -1;

        /// <summary>本席位本回合放弃过的牌（按**引用**比，同一张牌被重打出后是新实例 ⇒ 不误伤）。</summary>
        public readonly List<CardModel> Cards = new();
    }

    /// <summary>
    /// 本回合「**需要目标但大脑解析不到目标**」而放弃的牌，**按席位分槽**（r263）。
    ///
    /// 为什么要记住：这类牌**留在手牌里**，大脑每轮又会把它选中（分数不低）⇒ 不记住就会
    /// 反复触发"放弃"、把这一回合的出牌配额空转掉。记住之后从 <see cref="ResolveAutoplayHand"/>
    /// 的候选集里剔掉，其它牌照常打。
    ///
    /// ⚠ **为什么必须分槽（r263 修的是 r262 实机死锁）**：r261 用的是**单槽**（席位 + round + 一张列表），
    /// 而托管是**按席位逐个进作用域**的 —— 两个战神交替进入时，后一个会把席位键换掉并**清空列表**，
    /// 前一个的记录就没了 ⇒ 它那张牌重新被选中、再记一次（又清掉对方的）⇒ **互相清空 + 无限循环**
    /// （实机铁证：765 次"放弃"、`round` 一直停在 3、真人「结束回合」被「仍有可出牌角色」挡住）。
    /// **名单 / 熔断类状态一律按席位分槽**，不要用"最后一个席位"这种单槽键。
    /// </summary>
    private static readonly Dictionary<ulong, MissingTargetSkipSlot> _missingTargetSkipSlots = new();

    /// <summary>
    /// 本局「**托管打这张牌会抛异常**」的名单（键 = `card.Id.ToString()`，跨席位共用）。
    /// 见 <see cref="MarkCardUnplayableByHosted"/>。
    /// </summary>
    private static readonly HashSet<string> _unplayableByHostedCardEntries = new();

    /// <summary>
    /// 把一张"托管打它会抛异常"的牌记入名单（r262）。
    ///
    /// 实战触发（2026-10-11 实机）：沙耶 mod 的「色素细胞」`FIGURE_SAYA-PIGMENT_CELL_CARD` 被托管打出时抛
    /// `Index was out of range`（第三方卡效果内部）⇒ 出牌链在半途断掉 ⇒ **卡面残留在出牌区正中央**
    /// （用户现象），牌的数据还留在手牌 ⇒ 之后统计/合体按数据搬走它时，手牌里就出现**没 holder 的"空气牌"**。
    ///
    /// 处置：记入名单 ⇒ ① 从大脑候选集里剔除（不再重试，否则每回合空转 + 每次都新增一个残留卡面）；
    /// ② 真人完全不受影响（牌留在手牌，**可自己打**）。名单按**局**清（换局/读档重新试，见
    /// <see cref="ResetTakeoverFallbackState"/>）。
    /// </summary>
    private static void MarkCardUnplayableByHosted(ulong seatId, CardModel card, Exception exception, int round)
    {
        string key = card.Id.ToString();
        if (!_unplayableByHostedCardEntries.Add(key))
        {
            return;   // 已经记过（同局内只报一次）
        }

        LocalMultiControlLogger.Warn(
            $"托管出牌抛异常 ⇒ 本局不再让托管打这张牌（真人可自己打）: player={seatId}, round={round}, "
            + $"card={key}, error={exception.Message}（名单共 {_unplayableByHostedCardEntries.Count} 张）");
    }

    /// <summary>
    /// 这张牌**必须**有目标才能打吗？（r261；r388 补上 `RandomEnemy`）
    ///
    /// 白名单=**明确不需要目标**的目标类型（`Self` / `None` / `AllEnemies` / `AllAllies` / **`RandomEnemy`**），
    /// **白名单之外一律按"需要目标"处理** —— 包括 **第三方 mod 自定义的 `TargetType`**：
    /// 本环境实测（2026-10-11）猪猪 mod 的「抱猪」`YUWANCARD-PIG_HUG` 就是自定义目标类型，
    /// 大脑的 `_ => null` 解析不到目标，而原实现把 `target=null` 直接交给原版出牌链
    /// ⇒ **出牌流程卡住、卡面停在屏幕中间**（用户实机现象）。
    /// 宁可**放弃这一张**（牌留在手牌、真人可自己打），也不要把"无目标的出牌"交出去。
    ///
    /// ⚠ r388（2026-11-21 实机日志）：漏了 `RandomEnemy` ⇒ 瓦库一局里 **12 次** 放弃「圣光小风暴 /
    /// 银之斩 / 蛇之环」这类随机目标牌（四席每人手里压着一张到终局，等于每人少一张输出）。
    /// 名单/判据统一在 <see cref="WakuuPlayQueuePolicy.TargetTypeRequiresTarget"/>（纯逻辑、可单测）；
    /// 这里只用枚举名做**一次性缓存**，避免每张候选牌都 `ToString()`（r329 热路径教训）。
    /// </summary>
    private static readonly Dictionary<TargetType, bool> _requiresTargetByType = new();

    private static bool RequiresTarget(CardModel card)
    {
        TargetType targetType = card.TargetType;
        if (_requiresTargetByType.TryGetValue(targetType, out bool cached))
        {
            return cached;
        }

        bool requires = WakuuPlayQueuePolicy.TargetTypeRequiresTarget(targetType.ToString());
        _requiresTargetByType[targetType] = requires;
        return requires;
    }

    /// <summary>
    /// 这张牌是否**必须场上有敌人**才有意义（AnyEnemy / AllEnemies / RandomEnemy）。
    ///
    /// 2026-11-10 用户口径：存在"没有敌人可以攻击"的窗口 —— 最典型是【实验体】被打死后、复活前
    /// （`HittableEnemies` 为空）。这时敌方目标牌打出去只会空转（原版会随机取目标、取不到就进堆），
    /// 托管应当把它们当成"现在打不了"，去做格挡/铺能力/抽牌。
    /// </summary>
    private static bool RequiresEnemyPresence(CardModel card) => card.TargetType switch
    {
        TargetType.AnyEnemy => true,
        TargetType.AllEnemies => true,
        TargetType.RandomEnemy => true,
        _ => false,
    };

    /// <summary>当前有没有"能打的敌人"；战斗中状态读不到时按"有"处理（保守，不擅自禁用出牌）。</summary>
    private static bool HasHittableEnemies(ICombatState? combatState)
    {
        if (combatState == null)
        {
            return true;
        }

        try
        {
            foreach (Creature? enemy in combatState.HittableEnemies)
            {
                if (enemy != null && enemy.IsAlive)
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// 「场上没有敌人 ⇒ 这张敌方目标牌现在打不了」——托管口径的一处扩展。
    ///
    /// 必须同时接进 `<see cref="ResolveAutoplayHand"/>`（喂大脑的候选集）与
    /// `<see cref="HasHostedPlayableCards"/>`（看门狗 / 战神收口 / 真人结束回合门）：
    /// 两处不同口径就会出现 r262 那类"托管没牌可打、收口却说还有牌"的死锁。
    /// </summary>
    private static bool IsBlockedByMissingEnemies(Player player, int round, CardModel card)
    {
        if (!RequiresEnemyPresence(card))
        {
            return false;
        }

        if (HasHittableEnemies(player.Creature?.CombatState))
        {
            return false;
        }

        string key = $"{round}:{player.NetId}";
        if (_missingEnemiesLogged.Add(key))
        {
            LocalMultiControlLogger.Info(
                $"瓦库出牌跳过「敌方目标牌」（当前场上没有可攻击的敌人）: player={player.NetId}, round={round}, "
                + $"card={card.Id.Entry}, targetType={card.TargetType}（有敌人后自动恢复）");
        }

        return true;
    }

    /// <summary>「场上没有敌人」提示的去重（键 = `回合:席位`，随回合推进清理）。</summary>
    private static readonly HashSet<string> _missingEnemiesLogged = new();

    /// <summary>「没有箭的射击牌被跳过」提示的去重（键 = `回合:席位`，随回合推进清理）。</summary>
    private static readonly HashSet<string> _noArrowSkipLogged = new();

    /// <summary>「斩杀收益牌留在手里等斩杀」提示的去重（键 = `回合:席位`，随回合推进清理）。</summary>
    private static readonly HashSet<string> _killBonusHoldLogged = new();

    /// <summary>「敌方全部无实体」提示的去重（键 = `回合:席位`，随回合推进清理）。</summary>
    private static readonly HashSet<string> _intangibleRoundLogged = new();

    /// <summary>
    /// 「托管口径说有牌、本次却一张没出」提示的去重（键 = `回合:席位`，随回合推进清理）。
    /// r422 实机教训：这个不一致会让看门狗无限空转、回合永远收不了，必须在日志里点名。
    /// </summary>
    private static readonly HashSet<string> _hostedZeroPlayLogged = new();

    /// <summary>
    /// 本回合敌方**全部**处于【无实体】（`IntangiblePower`：受到的伤害被压成 1）时打一条锚点。
    ///
    /// 为什么在出牌循环里打（而不是大脑里）：`IWakuuCombatBrain` 约定"快路径无副作用"，
    /// 日志属于副作用 —— 与"评分出牌"锚点同一处理方式。判读时靠它解释"这回合为什么在铺格挡/能力"。
    /// </summary>
    private static void LogIntangibleRoundOnce(Player player, ICombatState combatState)
    {
        bool any = false;
        try
        {
            foreach (Creature? enemy in combatState.HittableEnemies)
            {
                if (enemy == null || !enemy.IsAlive)
                {
                    continue;
                }

                any = true;
                if (enemy.GetPowerAmount<IntangiblePower>() <= 0)
                {
                    return; // 还有能正常掉血的敌人 ⇒ 不算"全部无实体"
                }
            }
        }
        catch
        {
            return;
        }

        if (!any)
        {
            return;
        }

        string key = $"{combatState.RoundNumber}:{player.NetId}";
        if (_intangibleRoundLogged.Add(key))
        {
            LocalMultiControlLogger.Info(
                $"瓦库出牌：敌方全部处于【无实体】（伤害恒为 1），本回合优先非攻击牌: "
                + $"player={player.NetId}, round={combatState.RoundNumber}");
        }
    }

    /// <summary>
    /// 诊断：托管口径（<see cref="HasHostedPlayableCards"/>）认为还有可打的牌，本次出牌循环却一张都没出。
    ///
    /// 这**不应该发生**：两边必须同口径（见 r422 死锁 —— 大脑按"敌方免伤"过滤攻击牌，
    /// 而收口判据没过滤 ⇒ 回合收不了、看门狗每 1ms 空转一次，实机 85 次）。
    /// 每回合每席位只报一条，避免刷屏。命中即说明有新的判据分叉，先修判据而不是加强制收口。
    /// </summary>
    private static void LogHostedZeroPlayMismatchOnce(Player player, int round)
    {
        string key = $"{round}:{player.NetId}";
        if (!_hostedZeroPlayLogged.Add(key))
        {
            return;
        }

        LocalMultiControlLogger.Warn(
            "托管出牌判据不一致：托管口径仍认为有可出牌，但本次出牌循环一张都没出"
            + $"（会导致回合收不了 + 看门狗空转，请检查选牌判据与 HasHostedPlayableCards 是否分叉）: "
            + $"player={player.NetId}, round={round}");
    }

    /// <summary>
    /// 出牌异常之后的**残影收尾**（r263）：把那张牌滞留在**出牌区**（PlayContainer / 出牌队列）的卡面节点收掉，
    /// 并延后一次手牌 UI 重建 —— 因为"出牌链半途断掉"时那张牌的手牌 holder 已经被摘走、数据却还留在手牌堆，
    /// 手牌 UI 就会少一个 holder（之后统计/合体按数据搬走它时表现为**没 holder 的"空气牌"**）。
    ///
    /// <list type="number">
    /// <item><b>为什么必须收</b>：r262 已按 `card.Id` 记"本局不让托管打"名单，但名单只保证**不再重试** ——
    ///   第一次尝试留下的那个卡面**没有任何人收拾**（2026-10-11 实机：黑名单生效了，「不死之烟」仍停在屏幕中间）。</item>
    /// <item><b>为什么延后重建**手牌 UI**：r111 教训 —— 出牌途中整表重建会打断出牌链。这里统一走已有的
    ///   <c>LocalMultiControlRuntime.ScheduleDeferredCombatUiRefresh</c>（`CallDeferred` + 等"不在出牌/选牌中"
    ///   才真重建、超次数放弃）。</item>
    /// <item><b>只在"残影确实存在"时才做</b>：出牌链正常跑完时 `FindOnTable` 在出牌区找不到节点 ⇒ 本方法直接返回，
    ///   不会平白重建 UI。</item>
    /// </list>
    ///
    /// 纯表现层：任何异常都只 WARN，绝不上抛（调用点在 catch 里，不能再制造第二个异常）。
    /// </summary>
    private static void CleanupStuckPlayAreaNode(CardModel card, string reason)
    {
        try
        {
            NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
            if (combatUi == null)
            {
                return;
            }

            // 出牌区 = "正在执行"的 PlayContainer + "排队中"的出牌队列；两处都没有 ⇒ 没有残影。
            NCard? stuck = combatUi.GetCardFromPlayContainer(card) ?? combatUi.PlayQueue.GetCardNode(card);
            if (stuck == null)
            {
                return;
            }

            LocalMultiControlLogger.Warn(
                $"出牌异常后回收滞留在出牌区的卡面（数据层不动、手牌 UI 延后重建）: reason={reason}, "
                + $"card={card.Id.Entry}, owner={card.Owner?.NetId.ToString() ?? "null"}");
            CardNodeVisualCleanup.FadeOutAndFree(stuck);

            // 手牌 UI 只渲染**受控席位**的手牌 ⇒ 只有它自己的牌才有"少一个 holder"这回事。
            ulong ownerSeatId = card.Owner?.NetId ?? 0UL;
            if (ownerSeatId != 0UL && LocalSeatSource.CurrentSeats().IsControlled(ownerSeatId))
            {
                LocalMultiControlRuntime.ScheduleDeferredCombatUiRefresh(ownerSeatId);
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"回收滞留卡面失败（纯表现层，已忽略）: card={card.Id.Entry}, error={exception.Message}");
        }
    }

    /// <summary>这张牌本回合（**该席位**的）是否已被记入"没目标所以不打"的名单。</summary>
    private static bool WasSkippedForMissingTarget(ulong seatId, int round, CardModel card)
    {
        if (!_missingTargetSkipSlots.TryGetValue(seatId, out MissingTargetSkipSlot? slot) || slot.Round != round)
        {
            return false;   // 没有这个席位的记录 / 记录已过期（上一回合的）
        }

        foreach (CardModel skipped in slot.Cards)
        {
            if (ReferenceEquals(skipped, card))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 把这张牌记入"没目标所以不打"的名单（**按席位分槽**）；返回 <c>true</c> = 本次是新记入
    /// （调用方据此打一条 WARN；也是循环闸的输入，见 <see cref="WakuuPlayQueuePolicy.ShouldContinuePlayLoopAfterMissingTargetAbstain"/>）。
    ///
    /// 同席位/回合的重复记入返回 <c>false</c>：调用点把它当"过滤没生效"的信号收手（r263）。
    /// </summary>
    private static bool MarkSkippedForMissingTarget(ulong seatId, int round, CardModel card)
    {
        if (!_missingTargetSkipSlots.TryGetValue(seatId, out MissingTargetSkipSlot? slot) || slot.Round != round)
        {
            // 换回合（或第一次）⇒ 只重置**该席位**那一槽；其它席位的记录**必须原样保留**
            // （r261 的单槽写法就是在这里把别的战神记录清掉的）。
            slot = new MissingTargetSkipSlot { Round = round };
            _missingTargetSkipSlots[seatId] = slot;
        }

        if (WasSkippedForMissingTarget(seatId, round, card))
        {
            return false;
        }

        slot.Cards.Add(card);
        return true;
    }

    /// <summary>
    /// 托管口径：**这张牌现在是不是"托管打不了"**（r263 收敛的唯一判据）。
    ///
    /// 两类来源：
    /// <list type="number">
    /// <item><b>本局不让托管打</b>（<see cref="_unplayableByHostedCardEntries"/>）：托管打它会抛异常（第三方卡效果内部），
    ///   例如沙耶 mod「色素细胞」；按**局**清（真人不受影响，可自己打）；</item>
    /// <item><b>本回合不打</b>（<see cref="WasSkippedForMissingTarget"/>）：需要目标、但大脑解析不到目标
    ///   （第三方自定义 `TargetType`，例如猪猪 mod「抱猪」）；按**席位 + 回合**清。</item>
    /// </list>
    ///
    /// ⚠ 它同时被"喂给大脑的候选集"（<see cref="ResolveAutoplayHand"/>）与"还要不要驱动这条席位"
    /// （<see cref="HasHostedPlayableCards"/> → 看门狗调度 / 战神收口 / 真人结束回合门）消费：
    /// **两处必须同一口径**，否则就会出现 r262 那种"托管明知打不了、收口逻辑却认为它还有牌可出"的死锁。
    /// </summary>
    internal static bool IsExcludedFromHostedPlay(ulong seatId, int round, CardModel card)
    {
        return _unplayableByHostedCardEntries.Contains(card.Id.ToString())
            || WasSkippedForMissingTarget(seatId, round, card);
    }

    /// <summary>
    /// 该席位**托管还能打出**的牌吗？（r263：把"托管打不了"的牌从"可出牌"口径里剔掉）
    ///
    /// 原来的三处判定都用裸 `card.CanPlay()`（看门狗调度 / 战神空闲收口 / 真人「结束回合」门），
    /// 于是一张"数据上能打、托管一打就卡"的牌会让整条链互相等死：托管不再出牌、收口又说"还有牌"。
    /// 统一问这里，行为才自洽。
    /// </summary>
    internal static bool HasHostedPlayableCards(Player player, int round)
    {
        // r454（2026-12-06 实机）：**这一席本回合已经结束回合**（含【虚空形态】这类卡牌强制的
        // `PlayerCmd.EndTurn(canBackOut: false)`）时，手牌还在但已经不能打了 ——
        // 不算"有活干"，否则全瓦库收口 / 结束回合门会被它永久挡住（日志：
        // `全瓦库局自动收口未触发: reason=HostedSeatHasPlayableCard`，阻止=[…:has-playable]）。
        if (CombatManager.Instance.IsPlayerReadyToEndTurn(player))
        {
            return false;
        }

        CardPile? handPile = PileType.Hand.GetPile(player);
        if (handPile == null)
        {
            return false;
        }

        // r422：把"敌方全部免伤"算一次（逐张判会重复枚举敌人），再喂给逐张判据。
        bool allEnemiesDamageImmune = WakuuEnemyTargeting.AreAllHittableEnemiesDamageImmune(player.Creature?.CombatState);

        // 2026-12-01：冰淇淋 / 佩尔之泪 —— 大脑会主动"留着不打"的牌，这里也必须不算"有活干"，
        // 否则收口与结束回合门会认为这一席还有牌 ⇒ 回合永不收口、看门狗空转（r422 同类死循环）。
        WakuuHoldSituation hold = WakuuCardValue.DescribeHoldSituation(player, player.Creature?.CombatState);
        ICombatState? seatCombat = player.Creature?.CombatState;
        // 2026-12-18：条件不满足就不打的牌（打出 0 结算）与「给队友斩杀牌留血」共用同一份现场快照。
        WakuuConditionalPlaySnapshot conditionalSnapshot = WakuuConditionalPlay.Capture(player);
        bool anyPlayable = false;
        foreach (CardModel card in handPile.Cards)
        {
            if (card.CanPlay()
                && !IsExcludedFromHostedPlay(player.NetId, round, card)
                && !IsBlockedByMissingEnemies(player, round, card)
                && !WakuuEnemyTargeting.ShouldSkipHostedAttack(player, card, allEnemiesDamageImmune)
                && !ShouldHoldForEnergy(player, hold, card)
                // 2026-12-02 A：愚者"没有箭"时射击牌打出去什么都不结算（箭可能这回合内回来）。
                && !WakuuCardValue.IsShootWithoutArrow(card, player)
                // 2026-12-06：X 费攻击牌 X=0（没能量、也没【X 化合物】）打出去 0 伤害 ⇒ 不算"有活干"。
                && !WakuuCardValue.IsZeroValueXCostAttack(card, player)
                // 2026-12-05 D：**带【消耗】的**斩杀收益牌斩不掉时留着不打（口径 ①③④；致死线时这里会放行）。
                && !WakuuCardValue.ShouldHoldKillBonusCard(player, card, seatCombat)
                // 2026-12-13：**从指定牌堆选牌、而该堆此刻是空的**（【降灵】在抽牌堆空时打出去只花费用）。
                && !WakuuCardValue.IsEmptyPileSelection(card, player)
                // 2026-12-18：条件不满足 = 打出去什么都不会结算（被遗忘的仪式 / 咕嘟冒泡 / 契约终结 / 审判 …
                // 完整卡表见 WakuuConditionalPlayPolicy 类注释）。
                && !WakuuConditionalPlay.IsConditionalBlank(card, player, conditionalSnapshot, out _)
                // 2026-12-18：队友手上有能打出的斩杀收益牌且能斩杀这只非爪牙主敌人 ⇒ 不给队友抢击杀（留血）。
                && !WakuuConditionalPlay.IsReservedKillSkip(card, player, conditionalSnapshot, out _))
            {
                anyPlayable = true;
                break;
            }
        }

        if (!anyPlayable)
        {
            // r389 口径「闸门必须带被挡原因」：这里只会在这张手牌**确实**有无箭射击牌时打一条
            // （按回合去重），用来区分"规则生效"与"漏打了"。
            RemoveNoArrowShootCards(player, round, handPile.Cards);
            // 同上：留牌判据也必须留痕，否则"整回合一张没出"分不清是规则还是漏打。
            RemoveHeldKillBonusCards(player, round, handPile.Cards);
            // r454：零 X 攻击牌被跳过的留痕（同一条口径）。
            RemoveZeroValueXCostCards(player, round, handPile.Cards);
            // r472：空堆选牌被跳过的留痕（同一条口径 —— 闸门必须带被挡原因）。
            RemoveEmptyPileSelectionCards(player, round, handPile.Cards);
            // 2026-12-18：条件不满足的牌 / 留血牌的留痕（同一条口径）。
            RemoveConditionalBlankCards(player, round, handPile.Cards, conditionalSnapshot);
            RemoveReservedKillCards(player, round, handPile.Cards, conditionalSnapshot);
        }

        return anyPlayable;
    }

    /// <summary>
    /// 把"**此刻**没有可用箭的射击牌"从候选集里剔除（2026-12-02 用户点名 A）。
    ///
    /// 原版所有 `CardTag.Shoot` 牌都是先 <c>ArrowCmd.TryShootArrow</c>，取不到箭直接 return ——
    /// 牌照样消耗、能量照样花，攻击与附带效果一项都不结算。箭会在敌人被打中 3 次 / 死亡时拔回来，
    /// 所以**每次取候选集都要重算**，不能记进"本回合名单"。
    ///
    /// 没有这类牌时**零拷贝返回原列表**（行为与旧版逐字相同），并顺带打一条按 `回合:席位` 去重的锚点
    /// —— 供 <see cref="HasHostedPlayableCards"/> 在"无牌可出"那一侧复用（那边只借它的日志）。
    /// </summary>
    private static IReadOnlyList<CardModel> RemoveNoArrowShootCards(Player wakuu, int round, IReadOnlyList<CardModel> cards)
    {
        List<CardModel>? kept = null;
        List<string>? skipped = null;
        for (int i = 0; i < cards.Count; i++)
        {
            CardModel card = cards[i];
            if (!WakuuCardValue.IsShootWithoutArrow(card, wakuu))
            {
                kept?.Add(card);
                continue;
            }

            (skipped ??= new List<string>()).Add($"{card.Id.Entry}(无箭)");
            if (kept == null)
            {
                kept = new List<CardModel>(cards.Count);
                for (int j = 0; j < i; j++)
                {
                    kept.Add(cards[j]);
                }
            }
        }

        if (skipped == null)
        {
            return cards;
        }

        string key = $"{round}:{wakuu.NetId}";
        if (_noArrowSkipLogged.Add(key))
        {
            LocalMultiControlLogger.Info(
                $"托管口径跳过无箭射击牌（打出去不结算任何效果，等箭回来再打）: player={wakuu.NetId}, round={round}, "
                + $"跳过={skipped.Count}张[{string.Join(", ", skipped)}], 手牌={cards.Count}");
        }

        return kept!;
    }

    /// <summary>
    /// 把"现在斩不掉任何非爪牙敌人"的**斩杀收益牌（仅当前带【消耗】的）**从候选集里剔掉
    /// （2026-12-05 用户口径 D）。
    ///
    /// 口径（用户拍板）：① 斩不掉就留；② 致死线照打；③ 只剩它也留（空过回合）；
    /// ④ 只有当前带【消耗】的牌才留（不消耗的牌打掉还能抽回来，照旧能打就打）。
    /// ④ 读的是**卡面当前关键字**而非卡名 —— 附魔【灵魂之力】会把 Exhaust 去掉，此时狂宴 / 狩猎照打；
    /// 这类"本想留但没消耗"的牌会打一条 `托管口径未留斩杀牌` 锚点，专门用来实机验证这条交互。
    /// 与 <see cref="HasHostedPlayableCards"/> 同源 —— 那边"无牌可出"时也会借这条日志，
    /// 否则"收口认为还有牌、托管又不出"就会像 r422 那样空转。
    ///
    /// 没有这类牌时**零拷贝返回原列表**（行为与旧版逐字相同），命中时按 `回合:席位` 去重打锚点。
    /// </summary>
    private static IReadOnlyList<CardModel> RemoveHeldKillBonusCards(Player wakuu, int round, IReadOnlyList<CardModel> cards)
    {
        ICombatState? combatState = wakuu.Creature?.CombatState;
        List<CardModel>? kept = null;
        List<string>? held = null;
        List<string>? nonConsumed = null;
        for (int i = 0; i < cards.Count; i++)
        {
            CardModel card = cards[i];
            if (!WakuuCardValue.ShouldHoldKillBonusCard(wakuu, card, combatState))
            {
                kept?.Add(card);
                if (WakuuCardValue.IsNonConsumedKillBonusCard(card))
                {
                    (nonConsumed ??= new List<string>()).Add($"{card.Id.Entry}(无消耗)");
                }
                continue;
            }

            (held ??= new List<string>()).Add($"{card.Id.Entry}(消耗/斩不掉)");
            if (kept == null)
            {
                kept = new List<CardModel>(cards.Count);
                for (int j = 0; j < i; j++)
                {
                    kept.Add(cards[j]);
                }
            }
        }

        // 口径 ④ 的"不适用"也要留痕（每回合每席位一条）：实机验证【灵魂之力】是否真把消耗去掉时直接 grep 这里。
        if (nonConsumed != null && _killBonusHoldLogged.Add($"{round}:{wakuu.NetId}:nc"))
        {
            LocalMultiControlLogger.Info(
                $"托管口径未留斩杀牌（当前无【消耗】，照旧能打就打；附魔【灵魂之力】去掉消耗的牌走这条）: "
                + $"player={wakuu.NetId}, round={round}, 牌=[{string.Join(", ", nonConsumed)}]");
        }

        if (held == null)
        {
            return cards;
        }

        string key = $"{round}:{wakuu.NetId}";
        if (_killBonusHoldLogged.Add(key))
        {
            LocalMultiControlLogger.Info(
                $"托管口径留牌等斩杀（消耗牌斩不掉就不交，致死线例外）: player={wakuu.NetId}, round={round}, "
                + $"留={held.Count}张[{string.Join(", ", held)}], 手牌={cards.Count}");
        }

        return kept!;
    }

    /// <summary>
    /// 把"**X 费攻击牌且 X = 0**"（没能量、也没【X 化合物】）从候选集里剔除（2026-12-06 用户口径）。
    /// 这类牌打出去 0 伤害，白花一张牌、白占一次出牌配额（如【串刺】的 X 段命中）。
    /// 与 <see cref="HasHostedPlayableCards"/> 同源；没有这类牌时零拷贝返回原列表，并打一条按 `回合:席位` 去重的锚点。
    /// </summary>
    private static IReadOnlyList<CardModel> RemoveZeroValueXCostCards(Player wakuu, int round, IReadOnlyList<CardModel> cards)
    {
        List<CardModel>? kept = null;
        List<string>? skipped = null;
        for (int i = 0; i < cards.Count; i++)
        {
            CardModel card = cards[i];
            if (!WakuuCardValue.IsZeroValueXCostAttack(card, wakuu))
            {
                kept?.Add(card);
                continue;
            }

            (skipped ??= new List<string>()).Add($"{card.Id.Entry}(X=0)");
            if (kept == null)
            {
                kept = new List<CardModel>(cards.Count);
                for (int j = 0; j < i; j++)
                {
                    kept.Add(cards[j]);
                }
            }
        }

        if (kept == null)
        {
            return cards;
        }

        string key = $"{round}:{wakuu.NetId}";
        if (_zeroXCostSkipLogged.Add(key))
        {
            LocalMultiControlLogger.Info(
                $"托管口径跳过零 X 攻击牌（能量=0 且无【X 化合物】，打出去 0 伤害）: player={wakuu.NetId}, round={round}, "
                + $"跳过={skipped!.Count}张[{string.Join(", ", skipped)}], 手牌={cards.Count}");
        }

        return kept;
    }

    /// <summary>零 X 攻击牌跳过日志的去重键（`回合:席位`）。</summary>
    private static readonly HashSet<string> _zeroXCostSkipLogged = new();

    /// <summary>
    /// 把"**从指定牌堆选牌、而该堆此刻是空的**"的牌从候选集里剔除（2026-12-13 r471 局登记）。
    ///
    /// 【降灵】Seance / 【秘密技法】/【秘密武器】/【指导】/【许愿】/【冲锋！！】/【锁定】/【清淤】这类的
    /// `OnPlay` 只有一次 `FromCombatPile`：牌堆空时选牌返回空集合 ⇒ 牌照扣、能量照花，**什么都不结算**
    /// （r471 局实证：【降灵】抽牌堆已空仍按 `score=60` 打出，随后 `Player 4097 chose cards []`）。
    ///
    /// 卡表与判据在纯逻辑 <see cref="WakuuPileSelectionPolicy"/>，游戏信号在
    /// <c>WakuuCardValue.TryDescribeEmptyPileSelection</c>；这里只做"剔除 + 打锚点"。
    /// 与 <see cref="HasHostedPlayableCards"/> 同源（那边"无牌可出"时也会借这条日志），
    /// 否则"托管不出牌 / 收口说还有牌"就会像 r422 那样空转。
    ///
    /// 没有这类牌时**零拷贝返回原列表**（行为与旧版逐字相同），命中时按 `回合:席位` 去重打锚点。
    /// </summary>
    private static IReadOnlyList<CardModel> RemoveEmptyPileSelectionCards(Player wakuu, int round, IReadOnlyList<CardModel> cards)
    {
        List<CardModel>? kept = null;
        List<string>? skipped = null;
        for (int i = 0; i < cards.Count; i++)
        {
            CardModel card = cards[i];
            if (!WakuuCardValue.TryDescribeEmptyPileSelection(card, wakuu, out string emptyReason))
            {
                kept?.Add(card);
                continue;
            }

            (skipped ??= new List<string>()).Add($"{card.Id.Entry}({emptyReason})");
            if (kept == null)
            {
                kept = new List<CardModel>(cards.Count);
                for (int j = 0; j < i; j++)
                {
                    kept.Add(cards[j]);
                }
            }
        }

        if (skipped == null)
        {
            return cards;
        }

        string key = $"{round}:{wakuu.NetId}";
        if (_emptyPileSkipLogged.Add(key))
        {
            LocalMultiControlLogger.Info(
                $"托管口径跳过空堆选牌（选牌牌堆为空，打出去只花费用不结算）: player={wakuu.NetId}, round={round}, "
                + $"跳过={skipped.Count}张[{string.Join(", ", skipped)}], 手牌={cards.Count}");
        }

        return kept!;
    }

    /// <summary>「从指定牌堆选牌、而该堆是空的」被跳过日志的去重键（`回合:席位`）。</summary>
    private static readonly HashSet<string> _emptyPileSkipLogged = new();

    /// <summary>
    /// 把"**此刻条件不满足 = 打出去什么都不会结算**"的牌从候选集里剔除（2026-12-18 用户登记 ②）。
    ///
    /// 口径与卡表全在 <see cref="WakuuConditionalPlayPolicy"/> 类注释（被遗忘的仪式 / 咕嘟冒泡 / 契约终结 /
    /// 心神不宁 / 急躁 / 审判 / 乐观 / 未掘宝石 / 奥斯提牌 / 激发充能球 / 钉刺·回收·拔根·角力 / 狠揍 /
    /// 破灭·倾泻·横祸 / 计算值为 0 的攻击与格挡牌 …）。条件都是**每次取候选集现读**（牌堆 / 手牌 / 历史 /
    /// 敌人状态都会在回合内变），不记"本回合名单"。
    ///
    /// ⚠ 与 <see cref="HasHostedPlayableCards"/> 共用同一份判据（r422/r429 教训：过滤点必须同源）。
    /// 没有这类牌时零拷贝返回原列表，命中时按 `回合:席位` 去重打锚点（闸门必须带被挡原因）。
    /// </summary>
    private static IReadOnlyList<CardModel> RemoveConditionalBlankCards(
        Player wakuu,
        int round,
        IReadOnlyList<CardModel> cards,
        WakuuConditionalPlaySnapshot snapshot)
    {
        List<CardModel>? kept = null;
        List<string>? skipped = null;
        for (int i = 0; i < cards.Count; i++)
        {
            CardModel card = cards[i];
            if (!WakuuConditionalPlay.IsConditionalBlank(card, wakuu, snapshot, out string reason))
            {
                kept?.Add(card);
                continue;
            }

            (skipped ??= new List<string>()).Add($"{card.Id.Entry}({reason})");
            if (kept == null)
            {
                kept = new List<CardModel>(cards.Count);
                for (int j = 0; j < i; j++)
                {
                    kept.Add(cards[j]);
                }
            }
        }

        if (skipped == null)
        {
            return cards;
        }

        string key = $"{round}:{wakuu.NetId}";
        if (_conditionalBlankSkipLogged.Add(key))
        {
            LocalMultiControlLogger.Info(
                $"托管口径跳过条件不满足的牌（此刻打出去不结算任何效果，等条件满足再打）: player={wakuu.NetId}, round={round}, "
                + $"跳过={skipped.Count}张[{string.Join(", ", skipped)}], 手牌={cards.Count}");
        }

        return kept!;
    }

    /// <summary>
    /// 把"**打了会抢掉队友斩杀收益牌到手的击杀**"的牌从候选集里剔除（2026-12-18 用户登记 ③）。
    ///
    /// 口径：其它玩家（真人 / 瓦库）手牌里有能打出的斩杀收益牌、且**此刻就能斩杀**某只非爪牙主敌人时，
    /// 本席位托管不击杀那只主敌人（留血 = 不造成致命伤害；非致命输出照常）；本席位自己的斩杀收益牌、
    /// 爪牙（`IsPrimaryEnemy == false`）、致死线（先活下来）都不留。
    /// 与 <see cref="HasHostedPlayableCards"/> 同源；没有这种牌时零拷贝返回原列表，命中时按 `回合:席位` 打锚点。
    /// </summary>
    private static IReadOnlyList<CardModel> RemoveReservedKillCards(
        Player wakuu,
        int round,
        IReadOnlyList<CardModel> cards,
        WakuuConditionalPlaySnapshot snapshot)
    {
        if (!snapshot.Reservation.Active)
        {
            return cards;
        }

        List<CardModel>? kept = null;
        List<string>? skipped = null;
        for (int i = 0; i < cards.Count; i++)
        {
            CardModel card = cards[i];
            if (!WakuuConditionalPlay.IsReservedKillSkip(card, wakuu, snapshot, out string reason))
            {
                kept?.Add(card);
                continue;
            }

            (skipped ??= new List<string>()).Add($"{card.Id.Entry}({reason})");
            if (kept == null)
            {
                kept = new List<CardModel>(cards.Count);
                for (int j = 0; j < i; j++)
                {
                    kept.Add(cards[j]);
                }
            }
        }

        if (skipped == null)
        {
            return cards;
        }

        string key = $"{round}:{wakuu.NetId}";
        if (_reservedKillSkipLogged.Add(key))
        {
            LocalMultiControlLogger.Info(
                $"托管口径给队友斩杀留血（不击杀非爪牙主敌人，把击杀留给队友的斩杀收益牌；非致命伤害照常）: "
                + $"player={wakuu.NetId}, round={round}, 跳过={skipped.Count}张[{string.Join(", ", skipped)}], "
                + $"队友斩杀牌=[{snapshot.Reservation.DescribeKillerLabels()}], 手牌={cards.Count}");
        }

        return kept!;
    }

    /// <summary>「条件不满足 = 打出去什么都不会结算」被跳过日志的去重键（`回合:席位`）。</summary>
    private static readonly HashSet<string> _conditionalBlankSkipLogged = new();

    /// <summary>「给队友的斩杀牌留血」被跳过日志的去重键（`回合:席位`）。</summary>
    private static readonly HashSet<string> _reservedKillSkipLogged = new();

    /// <summary>
    /// 能量保留判据的统一入口（大脑与 <see cref="HasHostedPlayableCards"/> 共用）。
    /// 只在 `vakuuBrain=scored` 且身上有冰淇淋 / 佩尔之泪时生效，其余情况恒 false（行为零变化）。
    /// </summary>
    private static bool ShouldHoldForEnergy(Player player, in WakuuHoldSituation hold, CardModel card)
    {
        if (hold.Retention == WakuuEnergyRetention.None)
        {
            return false;
        }

        WakuuHoldCard holdCard = WakuuCardValue.DescribeHoldCard(card, player, hold.Retention);
        return WakuuCardValue.ShouldHold(in hold, in holdCard, out _);
    }

    /// <summary>
    /// 瓦库自动出牌的「手牌」读数（r230 兜底）：**只认属于该瓦库自己的牌**。
    ///
    /// 为什么需要这道过滤（2026-10-07 实机事故）：【合体】把牌**改归属**后若牌仍留在瓦库手里，
    /// 瓦库就会把它当成自己的牌**反复打** —— 实机一局里同一张牌实例每回合重打 60 张（撞
    /// <see cref="MaxCardsToPlayForm"/> 护栏上限）、卡牌节点暴涨（那局泄漏 6.1 万 CanvasItem）
    /// ⇒ 严重卡顿。根因（搬牌顺序）已在 <see cref="Models.Cards.LocalWakuuDaddyMergeCard"/> 修掉，
    /// 这里只是**兜底**：托管席位绝不该碰不属于它的牌；命中时打一条限流 WARN 点名，
    /// 让"牌没搬干净"这件事在日志里可见（否则表现为"瓦库莫名其妙打我的牌"）。
    ///
    /// 无外人的牌（正常路径）**零拷贝直接返回原列表**，行为与旧版逐字相同。
    /// </summary>
    private static IReadOnlyList<CardModel> ResolveAutoplayHand(Player wakuu, int round)
    {
        CardPile? handPile = PileType.Hand.GetPile(wakuu);
        if (handPile == null)
        {
            return Array.Empty<CardModel>();
        }

        IReadOnlyList<CardModel> cards = handPile.Cards;

        // r262（本局"托管打它会抛异常"）+ r261（本回合"需要目标但解析不到目标"）：
        // 两类"托管打不了"的牌都不再喂给大脑 —— 真人可自己打。口径收敛在 IsExcludedFromHostedPlay（r263）。
        if (_unplayableByHostedCardEntries.Count > 0 || _missingTargetSkipSlots.ContainsKey(wakuu.NetId))
        {
            cards = cards
                .Where((candidate) => !IsExcludedFromHostedPlay(wakuu.NetId, round, candidate))
                .ToList();
        }

        // 2026-11-10：场上没有敌人（如实验体复活前）时，敌方目标牌一律不喂给大脑
        // —— 与 HasHostedPlayableCards 同一口径，否则会出现"托管没牌、收口说还有牌"。
        if (cards.Count > 0 && !HasHittableEnemies(wakuu.Creature?.CombatState))
        {
            cards = cards
                .Where((candidate) => !IsBlockedByMissingEnemies(wakuu, round, candidate))
                .ToList();
        }

        // 2026-12-02 A：愚者"没有箭"时射击牌打出去什么都不结算 ⇒ 不喂给大脑（与 HasHostedPlayableCards 同源）。
        // 箭会在敌人被打中 3 次 / 死亡时回来，所以每次取候选集都重算；两个大脑（启发式 / 评分）都被这一处覆盖。
        cards = RemoveNoArrowShootCards(wakuu, round, cards);

        // 2026-12-05 D（用户口径 ①②③④）：**带【消耗】的**斩杀收益牌在斩不掉时留在手里，
        // 等能斩杀那回合再交；不消耗的牌打掉还能抽回来，照旧能打就打。
        // 与 HasHostedPlayableCards 同源（同 r261/r262 的排除判据模式），同样每次重算。
        cards = RemoveHeldKillBonusCards(wakuu, round, cards);

        // 2026-12-06：X 费攻击牌 X=0（没能量、也没【X 化合物】）⇒ 0 伤害，不喂给大脑（同上，两处同源）。
        cards = RemoveZeroValueXCostCards(wakuu, round, cards);

        // 2026-12-13：从指定牌堆选牌、而该堆此刻是空的（【降灵】抽牌堆空时打出去只花费用）⇒ 不喂给大脑
        // （同上，两处同源；每次取候选集现读 —— 抽牌/弃牌会让牌堆在回合内变）。
        cards = RemoveEmptyPileSelectionCards(wakuu, round, cards);

        // 2026-12-18：条件不满足 = 打出去 0 结算的牌（完整卡表见 WakuuConditionalPlayPolicy 类注释）
        // 与「给队友的斩杀牌留血」的牌都不喂给大脑。与 HasHostedPlayableCards 同源（两个大脑共用这一处过滤）。
        WakuuConditionalPlaySnapshot conditionalSnapshot = WakuuConditionalPlay.Capture(wakuu);
        cards = RemoveConditionalBlankCards(wakuu, round, cards, conditionalSnapshot);
        cards = RemoveReservedKillCards(wakuu, round, cards, conditionalSnapshot);

        foreach (CardModel card in cards)
        {
            if (card.Owner == wakuu)
            {
                continue;
            }

            if (_foreignHandWarnPlayerId != wakuu.NetId || _foreignHandWarnRound != round)
            {
                _foreignHandWarnPlayerId = wakuu.NetId;
                _foreignHandWarnRound = round;
                LocalMultiControlLogger.Warn(
                    $"瓦库手牌里混进了不属于它的牌，本回合出牌已忽略该牌: player={wakuu.NetId}, round={round}, "
                    + $"card={card.Id.Entry}, cardOwner={card.Owner?.NetId.ToString() ?? "null"}, handCount={cards.Count}");
            }

            return ApplyHazardPlayOrder(wakuu, round, cards.Where(candidate => candidate.Owner == wakuu).ToList());
        }

        return ApplyHazardPlayOrder(wakuu, round, cards);
    }

    /// <summary>
    /// 诅咒/状态牌的**出牌次序**（2026-11-10 用户口径「瓦库托管要处理诅咒牌和状态牌」，方案 B 三档）。
    ///
    /// 判定本体在纯逻辑 <see cref="WakuuHazardPlayPolicy"/>（可单测），这里只负责"读游戏信号 + 重排候选集"：
    /// <list type="bullet">
    /// <item><b>保命档</b>（留手里会掉血/会去世，或有沙坑倒计时）：只要**现在能打**就独占本轮候选
    ///   —— 拖到最后一旦能量被打空或回合被熔断，就真的掉血/去世；</item>
    /// <item><b>兜底档</b>（其它可打出的诅咒/状态牌）：排在所有普通牌之后，先打普通牌
    ///   （给消耗/弃牌效果留机会把它清掉），不占能量硬预留；</item>
    /// <item><b>普通牌</b>：原顺序不变。</item>
    /// </list>
    ///
    /// ⚠ 本方法**只影响"喂给大脑的候选集"**，不改 <see cref="HasHostedPlayableCards"/> 的答案 ——
    /// 两处口径不一致就会出现 r262 那类"托管不打牌、收口却说还有牌"的死锁。
    /// </summary>
    private static IReadOnlyList<CardModel> ApplyHazardPlayOrder(Player wakuu, int round, IReadOnlyList<CardModel> cards)
    {
        if (cards.Count == 0)
        {
            return cards;
        }

        var entries = new WakuuHandTierEntry[cards.Count];
        for (int i = 0; i < cards.Count; i++)
        {
            WakuuHandHazardTier tier = ClassifyHandHazardTier(cards[i], wakuu);
            // 只有保命档关心"现在能不能打"（决定要不要抢占这一轮），其余档不调 CanPlay（省一次判定）。
            entries[i] = new WakuuHandTierEntry(
                tier,
                tier == WakuuHandHazardTier.Survival && SafeCanPlay(cards[i]));
        }

        IReadOnlyList<int>? order = WakuuHazardPlayPolicy.ResolvePlayOrder(entries);
        if (order == null)
        {
            return cards; // 全是普通牌：零拷贝复用原列表，行为与旧版逐字相同
        }

        var ordered = new List<CardModel>(order.Count);
        foreach (int index in order)
        {
            ordered.Add(cards[index]);
        }

        LogHazardPlayOrderOnce(wakuu, round, cards, entries, ordered);
        return ordered;
    }

    /// <summary>
    /// 单张手牌分档：先看是不是诅咒/状态牌（快速路径），再看游戏自带的
    /// `HasTurnEndInHandEffect`（原版 `TOXIC`/`BECKON`/`DOUBT` 这类"留手里有回合结束效果"的牌都覆写它，
    /// 第三方 mod 的"不打出就去世"诅咒只要按同一惯例实现也能被认出来）。
    ///
    /// 狂乱逃离（`FRANTIC_ESCAPE`）是唯一需要名单的：它没有回合结束效果，危险来自
    /// `SandpitPower` 倒计时（归零时 `AfterRemoved` 直接 `Kill(force:true)` 把整队吞掉），
    /// 所以判据写成"名单内 + 自己被沙坑抓 + 倒计时已经不多"（阈值见
    /// <see cref="WakuuHazardPlayPolicy.SandpitUrgentTurns"/>：计数多时归兜底档省能量，计数少时才救命）。
    /// </summary>
    private static WakuuHandHazardTier ClassifyHandHazardTier(CardModel card, Player wakuu)
    {
        if (card.Type is not (CardType.Curse or CardType.Status))
        {
            return WakuuHandHazardTier.Normal;
        }

        bool survivalListed = string.Equals(card.Id.Entry, WakuuHazardPlayPolicy.FranticEscapeId, StringComparison.Ordinal);
        return WakuuHazardPlayPolicy.Classify(
            isCurseOrStatus: true,
            hasTurnEndInHandEffect: SafeHasTurnEndInHandEffect(card),
            isSurvivalListed: survivalListed,
            survivalConditionMet: survivalListed
                && WakuuHazardPlayPolicy.IsSandpitUrgent(GetSandpitTurnsRemaining(wakuu)));
    }

    /// <summary>`CanPlay()` 对第三方卡可能抛（卡内逻辑），托管这边一律按"打不了"处理。</summary>
    private static bool SafeCanPlay(CardModel card)
    {
        try
        {
            return card.CanPlay();
        }
        catch
        {
            return false;
        }
    }

    private static bool SafeHasTurnEndInHandEffect(CardModel card)
    {
        try
        {
            return card.HasTurnEndInHandEffect;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 自己被【沙坑】抓的**剩余计数**（`SandpitPower.Amount`：每敌方回合开始 -1，归零即刻被吞）。
    /// 没被抓 ⇒ 0。
    ///
    /// ⚠ r343 实机踩过的坑：**这个 Power 挂在敌人身上，不是玩家身上**。
    /// `TheInsatiable` 的施加方式是把 `sandpitPower.Target = 玩家` 之后
    /// `PowerCmd.Apply(..., base.Creature /* 沙虫自己 */, 4m, ...)` ⇒
    /// 问 `player.Creature.GetPowerAmount<SandpitPower>()` 永远是 0，
    /// 于是狂乱逃离整整一局都落在兜底档（r343 日志 `保命=[]` 全程为空）。
    /// 正确判据：扫**敌人**身上的 `SandpitPower`，看它的 `Target` 是不是我。
    /// 该 Power 是 `InstanceType.Instanced`（每个被抓的人一份），取最小的那份（最危险）。
    /// </summary>
    private static int GetSandpitTurnsRemaining(Player player)
    {
        try
        {
            Creature? me = player.Creature;
            ICombatState? combatState = me?.CombatState;
            if (me == null || combatState == null)
            {
                return 0;
            }

            int remaining = 0;
            foreach (Creature? enemy in combatState.Enemies)
            {
                if (enemy == null)
                {
                    continue;
                }

                foreach (var power in enemy.Powers)
                {
                    if (power is SandpitPower sandpit
                        && sandpit.Amount > 0
                        && ReferenceEquals(sandpit.Target, me)
                        && (remaining == 0 || sandpit.Amount < remaining))
                    {
                        remaining = sandpit.Amount;
                    }
                }
            }

            return remaining;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>手牌分档日志去重（键 = 席位 + 回合 + 分档摘要）。</summary>
    private static ulong _hazardOrderLogPlayerId;
    private static int _hazardOrderLogRound = -1;
    private static string? _hazardOrderLogSummary;

    private static void LogHazardPlayOrderOnce(
        Player wakuu,
        int round,
        IReadOnlyList<CardModel> cards,
        WakuuHandTierEntry[] entries,
        IReadOnlyList<CardModel> ordered)
    {
        var survival = new List<string>();
        var deferred = new List<string>();
        for (int i = 0; i < entries.Length; i++)
        {
            switch (entries[i].Tier)
            {
                case WakuuHandHazardTier.Survival:
                    survival.Add(entries[i].CanPlay ? cards[i].Id.Entry : cards[i].Id.Entry + "(打不动)");
                    break;
                case WakuuHandHazardTier.Deferred:
                    deferred.Add(cards[i].Id.Entry);
                    break;
            }
        }

        bool prioritizeSurvival = WakuuHazardPlayPolicy.ShouldPrioritizeSurvival(entries);
        // 沙坑判据的自证字段：计数 > 阈值时狂乱逃离会落在兜底档，没这个数字很难分辨"判对了"还是"又没读到"。
        int sandpitTurns = GetSandpitTurnsRemaining(wakuu);
        string sandpitText = sandpitTurns > 0
            ? $", 沙坑剩余={sandpitTurns}(≤{WakuuHazardPlayPolicy.SandpitUrgentTurns} 才按保命档)"
            : string.Empty;
        string summary = $"prioritize={prioritizeSurvival}, 保命=[{string.Join("/", survival)}], 兜底=[{string.Join("/", deferred)}]{sandpitText}";
        if (_hazardOrderLogPlayerId == wakuu.NetId && _hazardOrderLogRound == round && _hazardOrderLogSummary == summary)
        {
            return;
        }

        _hazardOrderLogPlayerId = wakuu.NetId;
        _hazardOrderLogRound = round;
        _hazardOrderLogSummary = summary;
        LocalMultiControlLogger.Info(
            (prioritizeSurvival
                ? "瓦库手牌分档：保命档优先（本轮候选只留保命牌）: "
                : "瓦库手牌分档：兜底档延后（先打普通牌，最后才打诅咒/状态牌）: ")
            + $"player={wakuu.NetId}, round={round}, {summary}, 候选={ordered.Count}/{cards.Count}");
    }

    /// <summary>「补登记网络卡牌 id 失败」的日志去重（只用于防刷屏，不参与判定）。</summary>
    private static readonly HashSet<ulong> _networkCardIdWarned = new();

    /// <summary>
    /// 把一张（从中途加进来的玩家手里拿到的）战斗牌**补登记**进 <c>NetCombatCardDb</c>。
    ///
    /// 背景：`NetCombatCardDb.StartCombat(players)` 只在**开战**时按 `state.Players` 遍历一次
    /// （登记 + 订阅各牌堆的 `ContentsChanged`）；而战神是**战斗中途中**加进来的、且刻意不进
    /// `runState.Players` ⇒ 它的牌从未登记 ⇒ 队列路径序列化时
    /// `NetCombatCard.FromCard(card)` → `GetCardId(card)` **抛**
    /// `Card … could not be found in combat ID database!`（r251 实机铁证：战神每轮都在
    /// 「瓦库评分出牌」之后抛这一条，牌一张都入不了队 ⇒ 战神永不 ready ⇒ **不能结束回合**）。
    ///
    /// `IdCardForTesting` 是官方公开的唯一登记入口（幂等，内部就是 `IdCardIfNecessary`：
    /// 已有 id 则跳过、`Owner == null` 则记 Error 并返回）。失败只记一次 WARN、**不打断出牌**。
    /// </summary>
    private static void RegisterNetworkCardId(CardModel card, Player player)
    {
        try
        {
            NetCombatCardDb.Instance.IdCardForTesting(card);
        }
        catch (Exception exception)
        {
            lock (_networkCardIdWarned)
            {
                if (_networkCardIdWarned.Count < 32 && !_networkCardIdWarned.Add(player.NetId))
                {
                    return;
                }
            }

            LocalMultiControlLogger.Warn(
                $"补登记战斗牌网络 id 失败（队列出牌可能失败）: player={player.NetId}, "
                + $"card={card.Id.Entry}, error={exception.Message}");
        }
    }

    /// <summary>
    /// 改进-2 / 方案 D 实验档：把这张牌作为 <c>PlayCardAction</c> 入**该瓦库自己的**动作队列。
    ///
    /// 用的就是原版「代理玩家出牌」那条路 —— <c>CardModel.EnqueueManualPlay</c> 全文只有一行：
    /// <c>RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(new PlayCardAction(this, target))</c>。
    /// <c>RequestEnqueue</c> 在本 mod 的场景（主机）会直接 `EnqueueWithoutSynchronizing` 并分配**全局递增
    /// action ID**，跨玩家顺序由 ID 决定（与真多人一致）；动作类型是 `CombatPlayPhaseOnly`，
    /// 非 PlayPhase 时会被它自己顺延（调用点已在看门狗里确认过 PlayPhase）。
    ///
    /// **逐张 await <c>action.CompletionTask</c>**（`GameAction` 公开的"等这个动作彻底跑完"），而不是
    /// "发一串再等"：每张牌执行完（含 `SpendResources` 与 `OnPlayWrapper`）才做下一次决策，
    /// 能量/手牌读数始终准确，也不会堆出一串注定被逐个 `Cancel` 的动作。
    ///
    /// 目标按**原版真人出牌口径**归一（见 <see cref="WakuuPlayQueuePolicy.ShouldUseResolvedTarget"/>）：
    /// 仅 `AnyEnemy` / `AnyAlly` 用大脑解析出来的目标，其余一律传 null —— `PlayCardAction` 会用
    /// <c>CardModel.IsValidTarget</c> 校验，"非 Any 的牌 + 非空目标"会被判非法而 `Cancel()`。
    /// 目标解析不到时**不构造动作**（避免必然被取消的入队），返回 false 让出牌循环收手。
    ///
    /// 返回 false = 本次没能出牌（牌仍在手牌），调用方应停止本轮出牌，交给看门狗下一轮重新判定。
    /// </summary>
    private static async Task<bool> TryPlayCardViaActionQueueAsync(
        Player player, WakuuPlannedAction next, int round)
    {
        CardModel card = next.Card!;

        // 🔴 r281 合体闸：这一席的手牌正被【合体】搬给别人 ⇒ **绝不能**再给它入队出牌。
        // `PlayCardAction` 会把"当时的主人"记进 Player，但执行时按 card.Owner 记名 / 扣费 ——
        // 牌一旦改归属，这条动作就会以真人的身份落地（2026-10-17 实机：合体后瓦库替真人打出手牌）。
        // 让步方式 = 本次不入队、返回 false 让出牌循环收手（合体结束后它手牌/能量本来就空了）。
        if (WakuuDaddyCombatState.IsMergeSeatGuardActive(player.NetId))
        {
            LocalMultiControlLogger.Info(
                $"瓦库出牌让位【合体收编手牌中，本次不入队】: player={player.NetId}, round={round}, "
                + $"card={card.Id.Entry}");
            return false;
        }

        bool isAnyTarget = card.TargetType is TargetType.AnyEnemy or TargetType.AnyAlly;
        Creature? target = WakuuPlayQueuePolicy.ShouldUseResolvedTarget(isAnyTarget) ? next.Target : null;

        // 🔴 r293（2026-10-21 实机）：大脑给的目标可能**已经阵亡 / 不可选中**（本局：`ASHEN_STRIKE` 的 AnyEnemy
        //   目标 `匕现` 已死 ⇒ `IsValidTarget` 为假 ⇒ `CanPlayTargeting` 为假）。原实现只 `return false`，
        //   看门狗下一轮又选中同一张 ⇒ **16ms 一圈空转**（实测 54 次）、瓦库整回合不出牌、画面狂闪。
        //   先换一个当前合法的目标；换不到再弃牌（并记入本回合弃牌名单，见下）。
        if (isAnyTarget && !card.IsValidTarget(target))
        {
            Creature? alternative = FindAlternativeTargetForHostedPlay(card, player);
            if (alternative != null)
            {
                LocalMultiControlLogger.Info(
                    $"瓦库出牌目标已改道（原目标不合法，可能已阵亡）: player={player.NetId}, card={card.Id.Entry}, "
                    + $"原={target?.LogName ?? "无"}, 改={alternative.LogName}");
                target = alternative;
            }
        }

        if (!card.CanPlayTargeting(target))
        {
            // 只有"牌本身能打、问题出在目标"才记入**本回合弃牌名单**（下一轮大脑就不会再选它）；
            // 费用/阶段类原因不记（下回合还能正常打）。
            bool targetProblem = card.CanPlay();
            bool newlyMarked = targetProblem && MarkSkippedForMissingTarget(player.NetId, round, card);
            LocalMultiControlLogger.Warn(
                $"瓦库出牌入队前检查未通过（牌留在手牌，交看门狗下一轮）: player={player.NetId}, round={round}, "
                + $"card={card.Id.Entry}, targetType={card.TargetType}, target={target?.LogName ?? "无"}, "
                + $"targetAlive={target?.IsAlive}, 目标问题={targetProblem}, 首次记入本回合弃牌={newlyMarked}");
            if (targetProblem && !newlyMarked)
            {
                // 循环闸（r293）：同一张"目标不合法"的牌被再次选中 ⇒ 弃牌名单没生效 ⇒ 收手，别再空转。
                LocalMultiControlLogger.Warn(
                    $"瓦库「目标不合法」的牌被重复选中 ⇒ 本回合收手（循环闸 r293）: player={player.NetId}, "
                    + $"round={round}, card={card.Id.Entry}");
            }
            return false;
        }

        // ★ 中途加进来的玩家（战神）必须先补登记这张牌的**网络 id**，否则队列动作序列化时必抛
        //   `Card … could not be found in combat ID database!`（见 RegisterNetworkCardId 的注释）。
        RegisterNetworkCardId(card, player);

        ulong startTick = Time.GetTicksMsec();
        PlayCardAction action = new(card, target);
        _pendingQueuePlays[player.NetId] = action;
        _pendingPlayExecStartMs.Remove(player.NetId);
        long execStartTick = 0L;
        try
        {
            RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(action);
            await action.CompletionTask;
        }
        catch (OperationCanceledException)
        {
            // 动作被 Cancel（牌已不在手牌 / 费用不够 / 目标失效 / 战斗收尾）→ 属正常收手，不上抛。
            LocalMultiControlLogger.Info(
                $"瓦库出牌入队后被取消（牌留在手牌，交看门狗下一轮）: player={player.NetId}, "
                + $"round={round}, card={card.Id.Entry}");
            return false;
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"瓦库出牌入队执行异常: player={player.NetId}, round={round}, "
                + $"card={card.Id.Entry}, error={exception.Message}");
            return false;
        }
        finally
        {
            // 只摘自己登记的那一条（正常结束 / 被取消 / 异常 / 被真人插队撤掉都走这里）。
            if (_pendingQueuePlays.TryGetValue(player.NetId, out PlayCardAction? tracked)
                && ReferenceEquals(tracked, action))
            {
                _pendingQueuePlays.Remove(player.NetId);
            }

            // r324：执行起点要**先读再摘**（摘掉了就只剩"总耗时"，判读时看不出是哪一段慢）。
            if (_pendingPlayExecStartMs.TryGetValue(player.NetId, out long recordedExecStart))
            {
                execStartTick = recordedExecStart;
                _pendingPlayExecStartMs.Remove(player.NetId);
            }
        }

        // r324：把「总耗时」拆成「等泵 / 执行」—— 等泵 = 排队等前面的动作跑完，执行 = 这张牌自己跑完。
        // 前者大 ⇒ 并发/调度问题；后者大 ⇒ 帧率问题（每张牌要 N 帧 × 每帧毫秒数）。
        long doneTick = (long)Time.GetTicksMsec();
        long enqueueTick = (long)startTick;
        long waitMs = Math.Max(0L, execStartTick - enqueueTick);
        long execMs = Math.Max(0L, doneTick - execStartTick);
        LocalPerfProbe.RecordHostedPlay(waitMs, execMs, queued: true);

        LocalMultiControlLogger.Info(
            $"瓦库出牌走动作队列完成（方案 D 实验档）: player={player.NetId}, round={round}, "
            + $"card={card.Id.Entry}, actionId={action.Id?.ToString() ?? "none"}, ms={doneTick - enqueueTick}, "
            + $"等泵={waitMs}ms, 执行={execMs}ms");

        // r133 收尾补偿：出牌加速把"玩家手动出牌"分支里那段"把卡牌节点从出牌区收走"的换堆补间
        // 一起跳过了，而原版正是靠那条补间 QueueFree 掉节点 ⇒ 不补偿的话卡面会滞留在出牌区。
        if (LocalWakuuAutopilotConfig.FastWakuuPlay)
        {
            ReleaseLeftoverPlayedCardNode(card);
        }

        return true;
    }

    /// <summary>
    /// 给"目标类"牌找一个**当前合法**的目标（r293：原目标已阵亡 / 不可选中时改道用）。
    /// 只在本席位自己的战斗里挑；挑不到返回 null（调用方按"目标问题"弃牌）。
    /// </summary>
    private static Creature? FindAlternativeTargetForHostedPlay(CardModel card, Player player)
    {
        try
        {
            ICombatState? state = player.Creature?.CombatState;
            if (state == null)
            {
                return null;
            }

            IReadOnlyList<Creature> candidates = card.TargetType == TargetType.AnyEnemy
                ? state.Enemies
                : state.Allies;

            foreach (Creature candidate in candidates)
            {
                if (candidate != null && candidate.IsAlive && card.IsValidTarget(candidate))
                {
                    return candidate;
                }
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"瓦库出牌目标改道失败（已忽略，按弃牌处理）: {exception.Message}");
        }

        return null;
    }

    /// <summary>
    /// 队列路径出牌加速的**收尾补偿**（r133）。
    ///
    /// **为什么需要**：`CardPlayVisualsSkipPatch` 强制 `skipCardPileVisuals: true` 后，
    /// `CardModel.OnPlayWrapper` 结尾的"移到结算堆"会走 `CardPileCmd.Add/Exhaust/RemoveFromCombat(...,
    /// skipVisuals: true)` —— 而这三个方法**只在这段被跳过的补间里** `QueueFreeSafely` 卡牌节点
    /// （`CardPileCmd.GetTweenForCardsChangingPiles`：`MoveCardNodeToNewPileBeforeTween` → 补间结束
    /// `QueueFreeSafely` / 消耗 VFX）。手动出牌分支的节点是 `AddDuringManualCardPlay` 建的（它**没有**
    /// 跳过形参），所以节点建了却没人收 ⇒ **卡面滞留在出牌区**（实机反馈）。
    /// 停下来补回"那条补间的最终效果"（只是没有动画）。
    ///
    /// **不做的事**：
    /// <list type="bullet">
    ///   <item>`CardType.Power` 一律不动 —— 原版 `RemoveFromCombat` 自己就刻意排除"出牌区里的 Power"
    ///         （改由 `PlayPowerCardFlyVfx` 收尾），跟着它走才不会打断能量牌的特效。</item>
    ///   <item>牌仍在出牌区（`Play`）或抽牌堆（`Draw`）时不动 —— 节点还该留着。</item>
    ///   <item>牌去手牌（`Hand`）时**交还手牌容器**而不是销毁 —— 与那条被跳过的补间一致。</item>
    /// </list>
    ///
    /// 归属判断用 `NCombatRoom.Instance.Ui.GetCardFromPlayContainer(card)`（只在"出牌区"里按模型找），
    /// 找不到就什么都不做 ⇒ 对没被加速 / 已被原版收走的牌是完全的空操作，**可以无条件调用**。
    /// </summary>
    private static void ReleaseLeftoverPlayedCardNode(CardModel card)
    {
        try
        {
            if (card.Type == CardType.Power)
            {
                return;
            }

            NCombatUi? ui = NCombatRoom.Instance?.Ui;
            if (ui == null)
            {
                return;
            }

            NCard? node = ui.GetCardFromPlayContainer(card);
            if (node == null)
            {
                return;
            }

            PileType? destination = card.Pile?.Type;
            if (destination == PileType.Play || destination == PileType.Draw)
            {
                return;
            }

            if (destination == PileType.Hand)
            {
                ui.Hand.Add(node);
                return;
            }

            // Discard / Exhaust / Deck / null（已移出战斗）：原版那条补间最后也是 QueueFree。
            node.QueueFreeSafely();
            LocalMultiControlLogger.Info(
                $"瓦库出牌加速（队列路径）：收回滞留在出牌区的卡牌节点: card={card.Id.Entry}, "
                + $"dest={destination?.ToString() ?? "none"}");
        }
        catch (Exception exception)
        {
            // 纯表现层补偿，绝不能反过来影响出牌。
            LocalMultiControlLogger.Warn($"收回滞留卡牌节点失败（不影响出牌）: {exception.Message}");
        }
    }

    /// <summary>
    /// 看门狗记账键（r325）：**战斗 ID + 回合 + 席位**，并在检测到换战斗时把上一场的记账整体清掉。
    ///
    /// **为什么必须带战斗 ID**：旧键 `回合:席位` 遇上"上一场战斗结束时还卡在 await 里、永不返回的
    /// 循环"，残键会留在 <see cref="_watchdogInFlight"/>；而下一场战斗的回合号又从 1 重来 ⇒ 键直接撞上
    /// ⇒ 该席位被 `watchdog-in-flight` 永久挡回、整局不再出牌（2026-10-28 实机：11 个瓦库里 8 个从第
    /// 3 场战斗起不出牌，它们活着且有手牌有能量）。
    ///
    /// 清账放在这里（唯一调度入口）而不是另开"战斗开始"钩子：换战斗后第一次调度顺手清掉即最新，
    /// 不依赖任何事件时序；这条路径也是"上一场有循环死在 await 里"的唯一可见点，所以顺手打一条 WARN。
    /// </summary>
    private static string HostedWatchdogKey(ICombatState combatState, Player player)
    {
        int combatId = CombatManager.Instance?.CurrentCombatId?.Value ?? HostedWatchdogKeyPolicy.UnknownCombatId;
        if (HostedWatchdogKeyPolicy.ShouldResetNamespace(_watchdogNamespace, combatId))
        {
            int leaked = _watchdogInFlight.Count;
            _watchdogInFlight.Clear();
            _watchdogLastRunAt.Clear();
            _watchdogStartedAtMs.Clear();
            _watchdogStuckWarned.Clear();
            _watchdogNamespace = combatId;
            if (leaked > 0)
            {
                LocalMultiControlLogger.Warn(
                    $"换战斗，清掉上一场遗留的看门狗记账 {leaked} 条（这些任务不会返回，旧键会挡住新战斗的同一席位）: "
                    + $"combatId={combatId}");
            }
        }

        return HostedWatchdogKeyPolicy.BuildKey(combatId, combatState.RoundNumber, player.NetId);
    }

    /// <summary>
    /// 桌上**任意一席**的出牌循环此刻是否还在飞（且不超过 <paramref name="maxAgeMs"/>）。
    ///
    /// 用途（2026-11-28，r410 实机日志定性）：战神「长时间调度不上」的 8s 兜底**不能**在
    /// "有人正打着牌"的时候累计。实测一局 34 次误杀都是 `reason=selector-scope-busy`，
    /// 而那个 busy 来自**别的席位（或它自己）正在跑一段 8s+ 的长出牌循环** —— 这属于正常排队，
    /// 不是卡住；按旧口径 8 秒到点就把战神回合强行结束，它手上还剩的牌就永远打不出去了
    /// （用户 2026-11-28：「我点结束回合，战神那一席也被结束（它还有牌没打）」）。
    ///
    /// ⚠ 真卡死的循环由 `HostedWatchdogKeyPolicy.IsStuckInFlight` 在调度侧按年龄清账，
    /// 这里同样按年龄过滤 ⇒ 超龄的记账不会把兜底永远按住。
    /// </summary>
    internal static bool HasAnyPlayLoopInFlight(long maxAgeMs)
    {
        if (_watchdogInFlight.Count == 0)
        {
            return false;
        }

        long nowMs = (long)Time.GetTicksMsec();
        foreach (string key in _watchdogInFlight)
        {
            if (_watchdogStartedAtMs.TryGetValue(key, out long startedAtMs)
                && startedAtMs > 0L
                && nowMs >= startedAtMs
                && nowMs - startedAtMs <= maxAgeMs)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// r326：该席位的**出牌循环**此刻是否还在飞（且不超过 <paramref name="maxAgeMs"/>）。
    ///
    /// 用途：结束回合门每帧都要"扫整桌手牌"判断托管还有没有牌可打，而**正在飞的那一席一定还有牌**
    /// （它正打着）⇒ 根本不用扫它。出牌期间手牌一直在变、缓存一直失效，这条能省掉绝大部分扫描
    ///（12 席实测每帧 8~17ms，最坏单帧 111ms = 用户说的"一卡一卡"）。
    /// <paramref name="maxAgeMs"/> 是安全阀：万一某条记账卡住不返回（r325 已按战斗清账，但同场内仍可能），
    /// 超过这个时长就不再当"还在飞"，避免它被永远当成"有牌可打"而挡住收口。
    /// </summary>
    internal static bool HasPlayLoopInFlight(ulong seatId, long maxAgeMs)
    {
        if (_watchdogInFlight.Count == 0)
        {
            return false;
        }

        return HostedWatchdogKeyPolicy.IsSeatInFlight(
            _watchdogInFlight, _watchdogStartedAtMs, seatId, (long)Time.GetTicksMsec(), maxAgeMs);
    }

    /// <summary>
    /// 该玩家此刻是否有"**我们替他入队的**"出牌动作没跑完（方案 D 队列路径）。
    ///
    /// 用途：`CardPlayVisualsSkipPatch`（队列路径出牌加速）要精确区分
    /// 「瓦库自动化出牌」（该加速）与「真人手动替瓦库出牌」（不该加速，观感倒退）。
    /// 登记表在 <see cref="TryPlayCardViaActionQueueAsync"/> 里"入队前写入、动作彻底跑完后摘除"，
    /// 而 `CardModel.OnPlayWrapper` 正是在这个窗口内被调用的 ⇒ 命中即为瓦库自动化出牌。
    /// inline 路径（`CardCmd.AutoPlay`）从不登记，天然返回 false（那条路径 r117 已单独传参加速）。
    /// </summary>
    public static bool HasPendingQueuePlay(ulong playerNetId)
    {
        return _pendingQueuePlays.ContainsKey(playerNetId);
    }

    /// <summary>
    /// r324 探针：记下「我们替该席位入队的这张牌**此刻真的开始执行**了」（由 `CardModel.OnPlayWrapper`
    /// 前缀调用，时间戳用于把每张牌拆成「等泵 / 执行」两段）。
    ///
    /// 只认**同一个牌实例**：真人手动替瓦库出牌、inline 自动出牌都可能落在同一席位同一时刻，
    /// 按牌实例比对才不会把别人的执行起点记到队列动作头上。
    /// 纯记录、不改任何状态；任何异常由调用方（补丁）的 try 兜住。
    /// </summary>
    internal static void NoteHostedPlayExecutionStarted(CardModel card, ulong playerNetId)
    {
        if (!_pendingQueuePlays.TryGetValue(playerNetId, out PlayCardAction? action))
        {
            return;
        }

        if (!ReferenceEquals(action.NetCombatCard.ToCardModelOrNull(), card))
        {
            return;
        }

        _pendingPlayExecStartMs[playerNetId] = (long)Time.GetTicksMsec();
    }

    /// <summary>
    /// 该牌此刻是否正处在一个**我们替托管席位入队、还没跑完**的出牌动作里（r281）。
    ///
    /// 用途：【合体】搬手牌前逐张过滤 —— `PlayCardAction` 构造时把 `Player` 记成**当时**的主人，
    /// 执行时却按 `card.Owner` 记名/扣费 ⇒ 牌被改归属之后，那条动作会以**新主人**的身份落地
    /// （2026-10-17 用户实机「合体后瓦库替我打出手牌」）。
    ///
    /// 只认我们自己登记的动作（`_pendingQueuePlays`）；inline `CardCmd.AutoPlay` 是就地执行、
    /// 牌早已离开手牌，天然落进"不在手牌里"那一档。
    /// </summary>
    /// <summary>
    /// 该席位此刻**正在打出**的那张牌（我们自己入队、还没跑完的托管出牌），没有则 null。
    ///
    /// 用途（r405）：选牌候选过滤 —— 打出去的那张牌不该再被"变化/消耗/丢弃"选中它自己
    /// （实机症状见 <see cref="LocalHandSelectionGuard"/>）。
    /// 只覆盖托管入队路径；节点层的判定（出牌队列 / 出牌区）由 <see cref="LocalHandSelectionGuard"/> 叠加。
    /// </summary>
    public static CardModel? TryGetHostedPlayingCard(ulong playerNetId)
    {
        try
        {
            return _pendingQueuePlays.TryGetValue(playerNetId, out PlayCardAction? action)
                ? action.NetCombatCard.ToCardModelOrNull()
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static bool IsCardPendingQueuePlay(CardModel card)
    {
        foreach (PlayCardAction action in _pendingQueuePlays.Values)
        {
            try
            {
                if (ReferenceEquals(action.NetCombatCard.ToCardModelOrNull(), card))
                {
                    return true;
                }
            }
            catch (Exception exception)
            {
                // 纯观测：解析不到就当作"没有在飞的动作"，不要把合体带崩。
                LocalMultiControlLogger.Warn(
                    $"合体前置检查：解析在飞动作的牌失败（已忽略）: {exception.Message}");
            }
        }

        return false;
    }

    /// <summary>
    /// 【合体】前置：把这一席**还没开始执行**的托管入队出牌动作撤掉（r281），返回撤掉的张数。
    ///
    /// **为什么撤而不是跳过**：合体的语义是"收编它的手牌+能量"。被抓在队列里的那张牌本来就还没执行，
    /// 撤掉它（`GameAction.Cancel()`，只撤 `WaitingForExecution`，从未开始 ⇒ 不扣费不结算）
    /// 就让它**回到手牌、跟着一起被搬走**，与用户对「合体」的预期一致；
    /// 不撤的话，那条动作会在改归属之后以真人的名义落地（就是这个 bug）。
    ///
    /// 撤完立刻把自己在 `_pendingQueuePlays` 的登记摘掉：`Cancel()` 的收尾是 `CallDeferred`
    /// （CompletionTask 下一帧才取消），而调用方**这一帧**就要逐张判定能不能搬 ——
    /// 不摘的话 `IsCardPendingQueuePlay` 会把它当成"仍在飞"而漏搬。
    /// 动作的 `finally` 里本来就带 `ReferenceEquals` 校验，这里先摘不会重复删除。
    /// </summary>
    public static int CancelPendingQueuePlaysForSeat(ulong netId, string source)
    {
        if (!_pendingQueuePlays.TryGetValue(netId, out PlayCardAction? action))
        {
            return 0;
        }

        string cardName = action.NetCombatCard.ToCardModelOrNull()?.Id.Entry ?? "unknown";
        if (!WakuuPlayQueuePolicy.ShouldCancelPendingPlayForHumanPlay(
                overlapEnabled: true,
                isWaitingForExecution: action.State == GameActionState.WaitingForExecution))
        {
            // 已在执行 / 正在等选择 ⇒ 撤不得（撤了会以非法状态收尾或打断选牌），
            // 交给调用方按"仍在飞"跳过这一张。
            LocalMultiControlLogger.Info(
                $"[瓦库的爹] 合体：瓦库那张牌已经开打，撤不回来（本次不搬它）: player={netId}, "
                + $"card={cardName}, state={action.State}, source={source}");
            return 0;
        }

        action.Cancel();
        if (_pendingQueuePlays.TryGetValue(netId, out PlayCardAction? tracked) && ReferenceEquals(tracked, action))
        {
            _pendingQueuePlays.Remove(netId);
        }

        LocalMultiControlLogger.Info(
            $"[瓦库的爹] 合体：撤掉瓦库尚未开始执行的入队出牌（让这张牌跟着手牌一起被收编）: "
            + $"player={netId}, card={cardName}, actionId={action.Id?.ToString() ?? "none"}, source={source}");
        return 1;
    }

    /// <summary>
    /// **真人**做出一个"要排队"的操作时让瓦库让路：把瓦库那些**还在排队、尚未开始执行**的入队动作撤掉，
    /// 让真人的那个动作成为队列里 ID 最小的那个，下一个就轮到它。
    ///
    /// 目前两个调用点（都是真人主动、UI 触发）：
    /// <list type="bullet">
    ///   <item>真人出牌 —— <c>CardModel.EnqueueManualPlay</c> 前缀（r127）；</item>
    ///   <item>真人点结束回合 / 撤销 —— <c>NEndTurnButton.CallReleaseLogic</c> 前缀（r128）。</item>
    /// </list>
    ///
    /// **为什么需要**：原版动作泵按**全局递增 action ID** 取下一个动作执行
    /// （`ActionQueueSet.GetReadyAction`），而并发出牌档下每个瓦库都持有一个"已入队、在排队"的动作
    /// （逐张 `await` 是 r121 为能量读数准确刻意做的）⇒ 真人点的东西**必然排在它们全部之后**。
    /// 实机日志（r126/r127，5 个瓦库）：
    /// 真人出牌要等 2~3 张瓦库牌结算（行 8784 入队 → 行 9019 生效）；
    /// 点结束回合同理（行 8184 入队 `EndPlayerTurnAction` id 24 → 行 8413 才执行，其间 id 25/26/27 三张瓦库牌）。
    ///
    /// **安全性**：被撤的动作**从未开始执行**（只撤 `GameActionState.WaitingForExecution`）⇒ 不扣能量、
    /// 不结算效果、牌仍在手牌，只是回到看门狗下一轮重新决策；`GameAction.Cancel()` 是原版自己的取消
    /// 通道（`NCardPlayQueue.RemoveCardFromQueueForCancellation` 会把它从出牌队列 UI 里撤掉，
    /// 非本地玩家只做移除动画、不动手牌）。**正在执行 / 正在等选择**的动作一律不撤（见纯函数注释）。
    ///
    /// 只在并发出牌档生效（`vakuuPlayOverlap` 开）；单瓦库串行路径本就最多 1 张在排队，行为不变。
    /// </summary>
    /// <param name="actorPlayerId">真人这次操作所针对的玩家（出牌是牌主人；结束回合是前台/点击目标角色）。</param>
    /// <param name="source">调用来源（日志用）。</param>
    public static void YieldPendingQueuePlaysToHuman(ulong actorPlayerId, string source)
    {
        if (!LocalWakuuAutopilotConfig.WakuuPlayOverlap || _pendingQueuePlays.Count == 0)
        {
            return;
        }

        List<string> cancelled = new();
        foreach (KeyValuePair<ulong, PlayCardAction> pair in _pendingQueuePlays.ToList())
        {
            PlayCardAction action = pair.Value;
            if (!WakuuPlayQueuePolicy.ShouldCancelPendingPlayForHumanPlay(
                    overlapEnabled: true,
                    isWaitingForExecution: action.State == GameActionState.WaitingForExecution))
            {
                continue;
            }

            string cardName = action.NetCombatCard.ToCardModelOrNull()?.Id.Entry ?? "unknown";
            action.Cancel();
            cancelled.Add($"{pair.Key}:{cardName}(id={action.Id?.ToString() ?? "none"})");
        }

        if (cancelled.Count > 0)
        {
            LocalMultiControlLogger.Info(
                $"瓦库并发出牌：真人操作优先，撤掉尚未执行的瓦库入队动作让真人插队: actor={actorPlayerId}, "
                + $"count={cancelled.Count}, 详情=[{string.Join(", ", cancelled)}], source={source}");
        }
    }

    public static bool TryScheduleWatchdog(Player player, string source)
    {
        return TryScheduleWatchdog(player, source, out _);
    }

    /// <param name="knownHasPlayableCards">
    /// r285：调用方**刚刚**已经算过「这一席托管还有牌能打吗」时传 <c>true</c>，省掉这里再扫一遍
    /// （每次扫描里每张牌都走 `CanPlay()` → `Hook.ShouldPlay` → `IterateHookListeners`，战神多时是纯浪费）。
    /// 传 <c>null</c>（默认）= 自己扫，行为与旧版一致。
    /// </param>
    public static bool TryScheduleWatchdog(Player player, string source, out string reason, bool? knownHasPlayableCards = null)
    {
        reason = "unknown";
        // r324：把这道"单次最大 456ms"拆成「前置判定 / 启动循环」两段（早退分支由 PhaseScope 自动结算，
        // 不会漏记）。启动循环那一段里还嵌着「重复手牌扫描」与「大脑决策」，两者各自另有子槽。
        using LocalPerfProbe.PhaseScope wdPhase = new(LocalPerfProbe.Slot.WdChecks);
        if (SelectorScopeInFlight() > 0)
        {
            // 并发出牌档（方案 D 第二步）：多瓦库就是要重叠，不能再因为「有作用域在飞」把别人挡回去。
            // 同一玩家的重复调度仍由下面的 `_watchdogInFlight` / 冷却时间兜住。
            WakuuPlayPath path = WakuuPlayQueuePolicy.DecidePath(
                LocalWakuuAutopilotConfig.WakuuPlayQueue,
                LocalSelfCoopContext.IsEnabled,
                IsVakuuFormMode(player));
            if (!WakuuPlayQueuePolicy.IsOverlappingQueuePlay(path, LocalWakuuAutopilotConfig.WakuuPlayOverlap))
            {
                reason = "selector-scope-busy";
                return false;
            }
        }

        if (LocalManualPlayGuard.IsActive)
        {
            reason = "manual-play-active";
            return false;
        }

        ICombatState? combatState = player.Creature.CombatState;
        if (combatState == null || combatState.CurrentSide != CombatSide.Player || CombatManager.Instance.IsOverOrEnding)
        {
            reason = "invalid-combat-state";
            return false;
        }

        // r283：额外回合（原版帕尔之眼 / 新三国「天意」这类**接管回合**效果）只让名单内的席位行动 ——
        // 不在名单里的席位这一回合没有行动权，绝不能替它调度出牌（见 TurnParticipationPolicy）。
        if (!TurnParticipationPolicy.CanDriveSeat(
                currentSideIsPlayer: true,
                isPartOfPlayerTurn: CombatManager.Instance.IsPartOfPlayerTurn(player)))
        {
            reason = "not-part-of-this-turn";
            return false;
        }

        // 该玩家自己的回合状态不适合再出牌 → 根本不调度看门狗（判定与出牌循环同一来源，见 WakuuTurnEndOrigin）：
        // 真正拦截在出牌循环里（`player-ready-to-end-turn`），这里只是避免每 300ms 空转一次
        // 并反复刷「瓦库自动出牌已熔断跳过本次执行」WARN。
        if (WakuuTurnEndOrigin.ShouldStopAutoplay(
                CombatManager.Instance.IsPlayerReadyToEndTurn(player),
                WakuuTurnEndOrigin.EndedExternally(player.NetId, combatState.RoundNumber),
                WakuuTurnEndOrigin.EndedByMod(player.NetId, combatState.RoundNumber),
                CombatManager.Instance.AllPlayersReadyToEndTurn()))
        {
            reason = "player-ready-to-end-turn";
            return false;
        }

        // 有弹层打开（含真人的牌堆/发现选牌）时不起看门狗，避免打断交互。
        if ((NOverlayStack.Instance?.ScreenCount ?? 0) > 0)
        {
            // r147 诊断：同一次阻塞只记一条「栈里是谁、节点在不在树里」——
            // inTree=False 即 r147 的自愈目标（幽灵弹层），inTree=True 才是真的有人在看界面。
            LocalOverlayPhantomGuard.NoteOverlayBlocked("wakuu-watchdog");
            reason = "overlay-open";
            return false;
        }

        // Phase 3（R11）：战神（临时席位）**没有**接管遗物，但同样要托管出牌 ⇒ relic 允许为空。
        RelicModel? relic = TryGetTakeoverRelic(player);
        if (relic == null && !LocalSelfCoopContext.IsTemporarySeat(player.NetId))
        {
            reason = "no-wakuu-relic";
            return false;
        }

        // r263：托管口径 —— "需要目标却没目标"或"效果会抛"的牌不算可出牌（见 HasHostedPlayableCards），
        // 否则这一席会被每帧反复调度、每次都撞同一个坑（r262 实机的空转/selector-scope-busy 挤压）。
        // r285：调用方（结束回合门）刚算过就传进来，别再扫一遍。
        if ((knownHasPlayableCards ?? HasHostedPlayableCards(player, combatState.RoundNumber)) != true)
        {
            reason = "no-playable-cards";
            return false;
        }

        string key = HostedWatchdogKey(combatState, player);
        long nowMs = (long)Time.GetTicksMsec();
        if (_watchdogInFlight.Contains(key))
        {
            // r325：**卡死在出牌里的循环会永久占住这个键**（实测：一场战斗结束时还停在
            // `await 出牌完成` 的任务，只要永不返回，`finally` 就永不执行）。
            // 旧实现的键是 `回合:席位` —— 下一场战斗的回合号从 1 重来 ⇒ **键撞上** ⇒
            // 那一席之后整局都不再被调度（2026-10-28 实机：11 个瓦库里有 8 个从第 3 场战斗
            // 起彻底不出牌，`门-看门狗调度统计` 全是 `rejected=watchdog-in-flight`）。
            // 这里给"同一场战斗内的真卡死"留一条超时兜底：超过阈值就当它是死的，放行重试。
            long startedAtMs = _watchdogStartedAtMs.TryGetValue(key, out long recordedStart) ? recordedStart : 0L;
            if (!HostedWatchdogKeyPolicy.IsStuckInFlight(startedAtMs, nowMs, WatchdogStuckInFlightMs))
            {
                reason = "watchdog-in-flight";
                return false;
            }

            long stuckMs = nowMs - startedAtMs;

            if (_watchdogStuckWarned.Add(key))
            {
                LocalMultiControlLogger.Warn(
                    $"瓦库看门狗在飞超时，判定该席的出牌循环已卡死并放行重试: player={player.NetId}, "
                    + $"round={combatState.RoundNumber}, 已卡={stuckMs}ms（阈值 {WatchdogStuckInFlightMs}ms）, source={source}");
            }

            _watchdogInFlight.Remove(key);
            _watchdogStartedAtMs.Remove(key);
        }

        if (_watchdogLastRunAt.TryGetValue(key, out long lastRunMs)
            && nowMs - lastRunMs < WatchdogRestartCooldownMs)
        {
            reason = "watchdog-cooldown";
            return false;
        }

        _watchdogLastRunAt[key] = nowMs;
        _watchdogStartedAtMs[key] = nowMs;
        _watchdogInFlight.Add(key);
        // r324：`RunWatchdogAsync` 会**同步**跑到第一个 await（决策 + 首张入队都在这一段里）
        // ⇒ 这一段才是「门-看门狗调度」尖峰的真正候选。
        wdPhase.Switch(LocalPerfProbe.Slot.WdStartLoop);
        TaskHelper.RunSafely(RunWatchdogAsync(key, relic, player, combatState, source));
        reason = "scheduled";
        return true;
    }

    private static async Task RunWatchdogAsync(
        string key,
        RelicModel? relic,
        Player player,
        ICombatState combatState,
        string source)
    {
        // R3 B4：钉扎前保存原值走唯一取数入口（读侧；写侧 `:995` 与还原 `:1041` 照旧）。
        ulong? previousNetId = LocalSeatSource.ContextSeatId();
        ulong previousSenderId = LocalSelfCoopContext.NetService?.NetId ?? 0UL;
        bool hasNetService = LocalSelfCoopContext.NetService != null;
        // 只有真的钉过上下文才还原（并发出牌档不钉，见下方说明）—— 避免并发下把别人刚设好的值"还原"掉。
        bool contextPinned = false;
        try
        {
            if (LocalManualPlayGuard.IsActive)
            {
                return;
            }

            if (!RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress || CombatManager.Instance.IsOverOrEnding)
            {
                return;
            }

            if (combatState.CurrentSide != CombatSide.Player)
            {
                return;
            }

            if (RunManager.Instance.ActionQueueSynchronizer.CombatState != ActionSynchronizerCombatState.PlayPhase)
            {
                return;
            }

            if (player.Creature.CombatState != combatState || !IsAutoplayHosted(player))
            {
                return;
            }
            // r263：托管口径（见 HasHostedPlayableCards）—— 只剩"托管打不了"的牌时不进作用域。
            // r324：这道扫描与结束回合门里的那次**重复**（门刚算完、`knownHasPlayableCards` 传了 true，
            // 但这里没接）⇒ 单独计时，判读时才知道"要不要把已知值传进来"。
            long rescanStart = LocalPerfProbe.Begin();
            bool hasPlayable = HasHostedPlayableCards(player, combatState.RoundNumber);
            LocalPerfProbe.End(LocalPerfProbe.Slot.WdHandRescan, rescanStart);
            if (!hasPlayable)
            {
                return;
            }

            EnsureWakuuPerspective(player, source);

            // 全局上下文钉法：inline 路径（就地执行、选牌链在同一异步链上）必须钉，否则归位判定全错；
            // 并发出牌档（方案 D 第二步）**绝不能钉** —— 出牌已交给游戏全局单泵执行、归属由
            // WakuuSelectorRegistry 按归属者分发，而两个瓦库的看门狗会互相覆盖这个全局单值，
            // 还会让原版把别人的出牌当成"我的牌"去做前台视觉（r109 那类 hand node 异常的来源）。
            WakuuPlayPath watchdogPath = WakuuPlayQueuePolicy.DecidePath(
                LocalWakuuAutopilotConfig.WakuuPlayQueue,
                LocalSelfCoopContext.IsEnabled,
                IsVakuuFormMode(player));
            // Phase 3（r253 合订教训）：**临时席位（战神）一律不钉全局上下文**。
            //  · 钉了 ⇒ 原版把"本机玩家"当成战神 ⇒ **真人手牌不可交互**（r250 实机"我不能出牌"）；
            //  · 而队列档对战神**根本走不通**（两层开战期登记都缺）：动作队列按正式玩家建
            //    （`ActionQueueSet.GetQueue(4096)` ⇒ `Tried to get local action queue for nonexistent player…`，r252 实机）
            //    + 网络卡牌 id 也没登记（`NetCombatCardDb` ⇒ `could not be found in combat ID database!`，r251 实机）。
            //  ⇒ 战神只能走 **inline 路径（`IsVakuuFormMode=false` ⇒ InlineAutoPlay）+ 不钉上下文**：
            //    inline 不需要动作队列，选牌链靠 `WakuuSelectorRegistry` 按归属分发；
            //    选牌那一刻的**短钉扎**由 `PlayerChoiceSynchronizerPatch` 自己负责（窗口是毫秒级，不锁真人）。
            bool skipContextPin = WakuuPlayQueuePolicy.IsOverlappingQueuePlay(
                    watchdogPath, LocalWakuuAutopilotConfig.WakuuPlayOverlap)
                || LocalSelfCoopContext.IsTemporarySeat(player.NetId);
            if (skipContextPin)
            {
                LocalMultiControlLogger.Info(
                    $"托管出牌：本次不钉全局上下文（归属走选择器注册表）: player={player.NetId}, source={source}");
            }
            else
            {
                LocalContext.NetId = player.NetId;
                LocalSelfCoopContext.NetService?.SetCurrentSenderId(player.NetId);
                contextPinned = true;
            }

            // 改进-2 / B1：量化「回合开始 hook → 出牌启动」的交接延迟（即 tick 调度延迟）。
            string intentKey = $"{combatState.RoundNumber}:{player.NetId}";
            if (_turnStartIntentAtMs.TryGetValue(intentKey, out ulong intentAtMs))
            {
                _turnStartIntentAtMs.Remove(intentKey);
                LocalMultiControlLogger.Info(
                    $"瓦库回合开始→出牌启动延迟: player={player.NetId}, round={combatState.RoundNumber}, "
                    + $"delayMs={Time.GetTicksMsec() - intentAtMs}, source={source}");
            }

            // Phase 3：战神没有接管遗物 ⇒ 走"显式 owner"那个重载。若仍传 null source 给原来那个重载，
            // `GetOwner(null, combatState)` 会把 Owner 静默解析成**战斗里第一个玩家**
            // （`HookPlayerChoiceContext.cs:97-106`）⇒ `OwnerId != _localPlayerId` ⇒ 选牌动作永不本地入队（挂死）。
            HookPlayerChoiceContext choiceContext = relic != null
                ? new HookPlayerChoiceContext(relic, player.NetId, combatState, GameActionType.CombatPlayPhaseOnly)
                : new HookPlayerChoiceContext(player, player.NetId, GameActionType.CombatPlayPhaseOnly);
            ulong playStartTick = Time.GetTicksMsec();
            Task action = ExecuteBeforePlayPhaseStartAsync(relic, choiceContext, player);
            await choiceContext.AssignTaskAndWaitForPauseOrCompletion(action);
            await action;
            LocalMultiControlLogger.Info(
                $"瓦库出牌耗时: player={player.NetId}, round={combatState.RoundNumber}, "
                + $"ms={Time.GetTicksMsec() - playStartTick}, source={source}");
            LocalMultiControlLogger.Info($"瓦库看门狗已重启自动出牌: player={player.NetId}, source={source}");
        }
        catch (Exception exception)
        {
            if (IsRunTeardown())
            {
                LocalMultiControlLogger.Info(
                    $"瓦库自动出牌看门狗在运行清理期正常中止（预期）: player={player.NetId}, source={source}, error={exception.Message}");
            }
            else
            {
                LocalMultiControlLogger.Warn($"瓦库看门狗重启失败: player={player.NetId}, source={source}, error={exception.Message}");
            }
        }
        finally
        {
            _watchdogInFlight.Remove(key);
            // r325：开始时刻与"超时已告警"标记一起摘掉（换战斗时也会整体清，见 HostedWatchdogKey）。
            _watchdogStartedAtMs.Remove(key);
            _watchdogStuckWarned.Remove(key);
            if (contextPinned)
            {
                LocalContext.NetId = previousNetId;
                if (hasNetService)
                {
                    LocalSelfCoopContext.NetService?.SetCurrentSenderId(previousSenderId);
                }
            }

            Callable.From(delegate
            {
                // 后台托管模式下前台从未切到瓦库（视角档位=不跟随/仅关键节点时），不需要也不应该再自动切走。
                if (ShouldSuppressForegroundSwitch(player, WakuuViewTrigger.ReactivePlay))
                {
                    return;
                }

                LocalMultiControlRuntime.RequestAutoSwitchToNonWakuuOncePerRound($"wakuu-watchdog-{source}");
            }).CallDeferred();
            ProbeAndRecoverSelectorStack($"wakuu-watchdog-finally-{player.NetId}-{combatState.RoundNumber}-{source}", allowRecover: true);
        }
    }

    public static void ProbeAndRecoverSelectorStack(string source, bool allowRecover)
    {
        SelectorStackSnapshot snapshot = SnapshotSelectorStack();
        int prunedStale;
        int effectiveInFlight = SelectorScopeInFlight(out prunedStale);
        LocalMultiControlLogger.Info(
            $"瓦库选择器栈探针: source={source}, selectorStackCount={snapshot.Count}, selectorStackTop={snapshot.TopType}, allVakuu={snapshot.AllVakuuSelectors}, inFlight={effectiveInFlight}, rawInFlight={_selectorScopeLeases.RawCount}, prunedStale={prunedStale}");

        if (!allowRecover || snapshot.Count <= 0)
        {
            return;
        }

        if (effectiveInFlight > 0)
        {
            return;
        }

        if (!snapshot.AllVakuuSelectors)
        {
            return;
        }

        if (TryClearSelectorStack(out int clearedCount))
        {
            LocalMultiControlLogger.Warn(
                $"检测到瓦库选择器栈残留，已执行自恢复清理: source={source}, clearedCount={clearedCount}, selectorStackTop={snapshot.TopType}");
        }
    }

    /// <summary>
    /// 此刻**有效**的出牌作用域在飞条数（超龄租约先剪掉再数）。
    /// 看门狗闸门与选择器栈探针都必须用这个口径 —— 裸计数会带着上一局泄漏的值把席位永久挡回。
    /// </summary>
    internal static int SelectorScopeInFlight() => SelectorScopeInFlight(out _);

    /// <inheritdoc cref="SelectorScopeInFlight()"/>
    /// <param name="prunedStale">本次顺带剪掉的超龄租约条数（诊断用）。</param>
    internal static int SelectorScopeInFlight(out int prunedStale)
    {
        return _selectorScopeLeases.CountActive(
            (long)Time.GetTicksMsec(), SelectorScopeStaleMs, out prunedStale);
    }

    /// <summary>
    /// **复位枢纽**（r358）：把作用域租约账本整体清掉，返回被清掉的条数（>0 时打一条点名日志）。
    ///
    /// 只该在"这些任务一定不会返回"的两个时刻调用：换战斗（`RefreshAutoEndTrackingForCombat`）
    /// 与退局（`OnRunCleanup`）。此时旧作用是上一场/上一局留下的，留着只会挡住新战斗的席位。
    /// 归还走令牌 ⇒ 被清掉的租约之后 `Release` 是空操作，不会把计数减成负数。
    /// </summary>
    internal static int ResetSelectorScopeLeases(string source)
    {
        int cleared = _selectorScopeLeases.ResetAll();
        // r477：闸门与账本同源作废 —— 不管账本还剩几条（可能已被超龄剪枝清成 0），
        // 复位都换代：旧闸门（可能被死任务永久占住）整体作废，等待者改排新闸门。
        int previousGateGeneration = _selectorScopeGate.Rotate(out bool gateWasHeld);
        if (cleared > 0 || gateWasHeld)
        {
            LocalMultiControlLogger.Warn(
                "已清掉遗留的出牌作用域租约（这些任务不会返回，留着会让非并发档席位永远被 selector-scope-busy 挡回）: "
                + $"cleared={cleared}, gateWasHeld={gateWasHeld}, gateGeneration={previousGateGeneration}->{previousGateGeneration + 1}, source={source}");
        }

        return cleared;
    }

    public static SelectorStackSnapshot SnapshotSelectorStack()
    {
        // 0.113：栈是「每玩家一栈」，这里给的是所有槽位的条目汇总（Count 为总和、TopType 取最后一个非空栈顶），
        // 调用方只需要"是否为 0 / 全是不是托管选择器"两个判据，语义保持不变。
        IReadOnlyList<object> entries = WakuuSelectorStackAccess.SnapshotEntries();
        if (entries.Count == 0)
        {
            return new SelectorStackSnapshot(
                0,
                WakuuSelectorStackAccess.IsReflectionReady ? "none" : "unavailable",
                allVakuuSelectors: false);
        }

        bool allVakuuSelectors = true;
        foreach (object selector in entries)
        {
            // 托管作用域可能压入游戏原生选择器或本 mod 的策略选择器，两者都视为瓦库选择器
            if (selector is not VakuuCardSelector and not LocalWakuuStrategySelector)
            {
                allVakuuSelectors = false;
                break;
            }
        }

        return new SelectorStackSnapshot(entries.Count, WakuuSelectorStackAccess.DescribeTop(), allVakuuSelectors);
    }

    /// <summary>
    /// 把某个选择器按**引用**从全局选择器栈里摘掉（并发出牌档的安全网，判定见
    /// <see cref="WakuuSelectorStackSurgery"/>）。
    ///
    /// 用于「作用域释放时它已不在栈顶」的交错情况：原版 <c>StackedSelectorScope</c> 只在
    /// 「自己仍是栈顶」时弹栈，否则它会被**永久留在栈里**，让所有「栈上无选择器」的判定失效。
    /// 不在栈里 = 空操作（正常单作用域路径就是这一条），返回是否真的摘掉了。
    /// </summary>
    internal static bool RemoveSelectorFromStackIfPresent(object selector)
    {
        // 0.113：栈按玩家拆开，按引用在**所有槽位**里找（命中哪个槽位摘哪个；都不在 = 空操作）。
        return WakuuSelectorStackAccess.RemoveByReference(selector);
    }

    private static bool TryClearSelectorStack(out int clearedCount)
    {
        // 0.113：只有"整栈全是托管选择器"的槽位才会被清（混合栈一律不动，与旧版保守口径一致）。
        clearedCount = WakuuSelectorStackAccess.ClearVakuuStacks();
        return clearedCount > 0;
    }

    private static void EnsureWakuuPerspective(Player player, string source)
    {
        // Phase 3：战神（临时席位）**永远不切前台**（它不在本地席位表里，`SwitchControlledPlayerTo`
        // 只会白打一条"忽略切换到第三方席位"的日志）。这里显式早退，语义也更准确。
        if (LocalSelfCoopContext.IsTemporarySeat(player.NetId))
        {
            return;
        }

        // 后台托管模式：瓦库形态角色不再切前台，直接以临时 owner 上下文出牌（视角档位=不跟随/仅关键节点时抑制）。
        if (ShouldSuppressForegroundSwitch(player, WakuuViewTrigger.ReactivePlay))
        {
            LocalMultiControlLogger.Info(
                $"瓦库形态后台模式，跳过自动切换视角: player={player.NetId}, source={source}");
            return;
        }

        // R3：前台取值走统一入口；原写法是"两者都空时回退 player 自己" ⇒ 等价于"已在前后台，直接返回"
        SeatRegistry seats = LocalSeatSource.CurrentSeats();
        ulong currentControlledPlayerId = seats.ForegroundSeatId;
        if (currentControlledPlayerId == 0UL || seats.IsForeground(player.NetId))
        {
            return;
        }

        LocalMultiControlLogger.Info($"瓦库自动操作前切换视角: {currentControlledPlayerId} -> {player.NetId}, source={source}");
        LocalMultiControlRuntime.SwitchControlledPlayerTo(player.NetId, $"wakuu-{source}");
    }

    /// <summary>
    /// 「模组自己收口后被放行」留痕（r124 首版有误 → r125 修正）：这一条是用户 2026-09-13 明确要求
    /// **保留**的行为（BUG-10 的 r123 收敛），但它依赖"收口后又拿到可出牌"这个不易自然出现的时序，
    /// 所以放行时打一条 INFO（每次「回合+玩家」只打一条），便于实机确认它真的生效了。
    ///
    /// **判据必须与闸门一致**：r124 首版只看 `IsPlayerReadyToEndTurn`，结果把**虚空形态**那种
    /// 外部强行结束也误报成"模组收口后继续出牌"（实机日志 8926 误报 / 8927 紧接着熔断）。
    /// 现在要求 `WakuuTurnEndOrigin.IsModIssuedExemption` 成立，并且**放在闸门之后调用** ——
    /// 即"闸门已经放行、这一次迭代会真的去打牌"才记录。
    /// </summary>
    private static void LogModIssuedEndExemptionOnce(Player player, int round)
    {
        if (!WakuuTurnEndOrigin.IsModIssuedExemption(
                CombatManager.Instance.IsPlayerReadyToEndTurn(player),
                WakuuTurnEndOrigin.EndedExternally(player.NetId, round),
                WakuuTurnEndOrigin.EndedByMod(player.NetId, round),
                CombatManager.Instance.AllPlayersReadyToEndTurn()))
        {
            return;
        }

        if (_modEndExemptionLogged.Add($"{round}:{player.NetId}"))
        {
            LocalMultiControlLogger.Info(
                $"瓦库在模组收口后继续出牌（本回合内又拿到可出牌，用户要求保留）: player={player.NetId}, round={round}");
        }
    }

    private static bool TryGetAutoplayUnsafeReason(ICombatState combatState, Player player, out string reason)
    {
        reason = string.Empty;
        // 2026-11-13：拆成四条独立判据 —— 战神局出现"熔断说 combat-not-in-progress、战斗却还在画面上"，
        // 三条原因混在一个 reason 里没法归因（`IsOverOrEnding` 在 0.113 就是 `!IsInProgress` 的镜像）。
        if (!RunManager.Instance.IsInProgress)
        {
            reason = "run-not-in-progress";
            return true;
        }

        if (!CombatManager.Instance.IsInProgress)
        {
            reason = "combat-not-in-progress(CombatManager.IsInProgress=false)";
            return true;
        }

        if (CombatManager.Instance.IsOverOrEnding)
        {
            reason = "combat-over-or-ending";
            return true;
        }

        if (RunManager.Instance.ActionQueueSynchronizer.CombatState != ActionSynchronizerCombatState.PlayPhase)
        {
            reason = $"sync-{RunManager.Instance.ActionQueueSynchronizer.CombatState}";
            return true;
        }

        if (combatState.CurrentSide != CombatSide.Player)
        {
            reason = $"side-{combatState.CurrentSide}";
            return true;
        }

        // r283：**额外回合**（原版帕尔之眼 / 新三国「天意」等接管回合的效果）只让 `PlayersTakingExtraTurn`
        // 里的席位行动。原来的守卫只问了"是不是玩家侧"，于是别人的额外回合里我们仍会替非参与者出牌
        // （`PlayCardAction` 不校验行动权）⇒ 白打牌 / 把额外回合的回合链搅乱。判据见 TurnParticipationPolicy。
        if (!TurnParticipationPolicy.CanDriveSeat(
                currentSideIsPlayer: true,
                isPartOfPlayerTurn: CombatManager.Instance.IsPartOfPlayerTurn(player)))
        {
            reason = "not-part-of-this-turn";
            return true;
        }

        // 该玩家**自己**的回合状态（逐玩家判定，不是全局），判据与理由见 WakuuTurnEndOrigin：
        //   ① 被**卡牌效果/原版强行结束**（虚空形态 `VoidForm.OnPlay` → `PlayerCmd.EndTurn(owner, false)`）
        //      或来源不明 → 停手（BUG-10；用户 2026-09-13 实机确认已修）；
        //   ② 被**模组自己收口**（无牌可出时 `TryEndAllPlayersWhenNoCards`）→ 只要还没"全员 ready"就放行，
        //      让它在**本回合内又因别人的效果拿到可出牌**时继续打（用户明确要求保留这条行为）；
        //   ③ 一旦 `AllPlayersReadyToEndTurn`（回合马上推进）→ 一律停手，不许打进攻城窗口。
        // 用**逐玩家**的 `IsPlayerReadyToEndTurn` 而不是全局 `PlayerActionsDisabled`：后者是单个布尔，
        // 且 mod 自己按**前台玩家**反复重算它（LocalMultiControlRuntime.cs:2457），代表不了每一个瓦库。
        if (WakuuTurnEndOrigin.ShouldStopAutoplay(
                CombatManager.Instance.IsPlayerReadyToEndTurn(player),
                WakuuTurnEndOrigin.EndedExternally(player.NetId, combatState.RoundNumber),
                WakuuTurnEndOrigin.EndedByMod(player.NetId, combatState.RoundNumber),
                CombatManager.Instance.AllPlayersReadyToEndTurn()))
        {
            reason = "player-ready-to-end-turn";
            return true;
        }

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        if (combatUi == null)
        {
            reason = "combat-ui-null";
            return true;
        }

        // 任何弹层（牌堆选牌/发现/确认框等）打开期间一律暂停自动出牌：
        // 既可能是真人正在交互（如酒狐合成选牌），也防止全局选择器被抢答。
        if ((NOverlayStack.Instance?.ScreenCount ?? 0) > 0)
        {
            LocalOverlayPhantomGuard.NoteOverlayBlocked("wakuu-play-guard");
            reason = $"overlay-open({NOverlayStack.Instance?.ScreenCount})";
            return true;
        }

        NPlayerHand hand = combatUi.Hand;
        if (hand.InCardPlay)
        {
            reason = "hand-in-card-play";
            return true;
        }

        if (hand.IsInCardSelection)
        {
            reason = "hand-in-card-selection";
            return true;
        }

        if (NTargetManager.Instance?.IsInSelection ?? false)
        {
            reason = "target-selecting";
            return true;
        }

        return false;
    }
}

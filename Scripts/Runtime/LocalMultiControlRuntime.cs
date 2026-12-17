using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using HarmonyLib;
using LocalMultiControl.Scripts.Models.Relics;
using LocalMultiControl.Scripts.Patch;
using LocalMultiControl.Scripts.Runtime.PureLogic;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.TopBar;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Saves;
using Godot;

namespace LocalMultiControl.Scripts.Runtime;

internal static class LocalMultiControlRuntime
{
    private static readonly LocalMultiSessionState Session = new LocalMultiSessionState();

    private static readonly HashSet<string> _wakuuAutoEndIssued = new HashSet<string>();
    private static readonly HashSet<int> _allPlayersAutoEndedRounds = new HashSet<int>();
    private static int _lastAutoEndCombatIdentity = -1;
    private static Vector2? _combatEnergyContainerDefaultPosition;

    /// <summary>战斗能量归属诊断日志去重（每场战斗入战时清一次，避免每回合刷屏）。</summary>
    private static readonly HashSet<string> _combatEnergyDiagKeys = new HashSet<string>();
    private static ulong? _pendingManualEndTurnPlayerId;
    private static int _pendingManualEndTurnRound = -1;

    /// <summary>结束回合按钮自愈（r104）节流：同一场战斗最多尝试间隔 500ms，失败日志每场最多 5 条。</summary>
    private static long _lastEndTurnReconcileAttemptMs;
    private static int _endTurnReconcileLogCount;

    /// <summary>
    /// 结束回合按钮对账的**逐帧入口**节流（r282）：真动作本来就有 500ms 节流，但"判定要不要自愈"那段
    /// 每帧都在跑反射（`AccessTools.Field` + 两次 `GetValue` 装箱）—— 10 个战神时属于纯浪费。
    /// 150ms 判一次足够（它只是兜底自愈，延迟 150ms 没有观感差别）。
    /// </summary>
    private const long EndTurnReconcileCheckIntervalMs = 150L;

    private static long _lastEndTurnReconcileCheckMs;

    /// <summary>
    /// 0.113：「敌人已清空、战斗却没结算」的自愈节流与"本场只补一次"标记。
    /// 只补一次是为了**防重复结算**（`CheckWinCondition` 内部会走 `EndCombatInternal` 发奖励）——
    /// 若原版自己随后也判一次，`IsInProgress` 已是 false，不会重复进。
    /// </summary>
    private const long CombatEndStallNudgeIntervalMs = 700L;

    private static long _lastCombatEndStallNudgeMs;

    private static int _combatEndNudgedCombatId = int.MinValue;

    private static int _combatEndNudgeCount;

    /// <summary>按钮内部 `_state` 字段的反射句柄（r282：解析一次，别每帧 `AccessTools.Field`）。</summary>
    private static FieldInfo? _endTurnButtonStateField;

    /// <summary>
    /// 「这一席托管还有没有能打的牌」的**跨 tick 复用**（r288）。
    ///
    /// 为什么需要：`HasHostedPlayableCards` 逐张走 `CanPlay()` → `Hook.ShouldPlay` →
    /// `CombatState.IterateHookListeners()`（**每次**都 `new List(玩家数×50)` 再遍历所有生物的能力/遗物）。
    /// 10 战神局实测：363 次/5s，最差窗口合计 **2554ms/5.18s**（约占墙钟一半）。
    ///
    /// 复用条件 = **状态签名没变**（回合号 / 能量 / 手牌张数 / 手牌实例哈希）+ 未超
    /// <see cref="HostedPlayableCacheTtlMs"/>。手牌或能量一变立刻重算 ⇒ **只容忍"能力类 buff 让某张牌
    /// 突然可打"这种极端情况**延迟 ≤ TTL。方向上也安全：缓存住的"有牌可打"只会让收口晚 ≤TTL；
    /// 缓存住的"无牌可打"最坏是把它这一回合少打一张牌（不是卡死 —— 出牌链自己还会复核 `CanPlay`）。
    /// </summary>
    private const long HostedPlayableCacheTtlMs = 400L;

    private static readonly Dictionary<ulong, HostedPlayableCacheEntry> _hostedPlayableCache = new();

    /// <summary>
    /// r326：**本 tick 门里算出来的**「每一席托管还有没有牌可打」，供点击路径复用。
    ///
    /// 为什么需要：真人点「结束回合」走的是 <see cref="TryManualEndTurnAutoCloseAllPlayers"/>，
    /// 它原来对每个本机席位**当场重扫整手牌**（`CanPlay()` → 62 个 mod 的钩子）。12 席实测单次
    /// **111ms**（2026-10-29 实机：用户「点结束回合特别卡」，探针 `门-手牌扫描 最大=111ms`）。
    /// 而门（每帧）本来就把同样的结论算了一遍 —— 复用它即可，最多晚 ≤<see cref="TickPlayableMemoFreshMs"/>。
    /// 语义上安全：这里只决定"要不要顺手替其他席位收口"，真结束回合仍由原版按真实状态判定。
    /// </summary>
    private static readonly Dictionary<ulong, bool> _tickPlayableMemo = new();

    private const long TickPlayableMemoFreshMs = 250L;

    /// <summary>
    /// r326：把"出牌循环在飞"当成"还有牌可打"的最大信任时长。超过就不再用这条捷径（回到真实扫描），
    /// 避免一条卡住的记账把这一席永远当成"还没打完"而挡住收口。
    /// </summary>
    private const long PlayLoopInFlightTrustMs = 60_000L;

    private static long _tickPlayableMemoAtMs;
    private static int _tickPlayableMemoRound = -1;

    private struct HostedPlayableCacheEntry
    {
        public int Round;
        public int Energy;
        public int HandCount;
        public long Signature;
        public long AtMs;
        public bool Value;
    }

    /// <summary>
    /// 「结束回合门 + 托管调度 + 战神收口」的**重活节流**（r282）。
    ///
    /// 为什么：这段逐帧跑，而且开销**随席位/手牌数线性放大**（每个托管席位都要扫一遍手牌判"还有能打的吗"，
    /// 再各自调度看门狗；战神一多就是十几个席位 × 十几张牌）。100ms 一次对"托管出牌调度"这种
    /// 人类感知不到的时序完全够用，却能把逐帧成本直接砍到 1/6。
    /// </summary>
    private const long HeavyAutoEndTickIntervalMs = 100L;

    private static long _lastHeavyAutoEndTickMs;

    /// <summary>
    /// r358：临时席位（战神）"托管调度一直被挡"的起算时刻（key = 席位 NetId，值 = 首毫秒）。
    ///
    /// 为什么需要：战神的出牌由看门狗驱动，而看门狗可能被**别人的作用域/自己卡住的循环**长期挡回
    /// （当日实机 = 泄漏的 `selector-scope-busy`）。它手里还有"托管能打"的牌 ⇒ 空闲收口（
    /// `TryEndIdleWarGodTurns`）不敢替它 ready ⇒ 它这一席永远不 ready ⇒ 真人「结束回合」推不动回合。
    /// 超过 <see cref="TempSeatSchedulingStallGraceMs"/> 还挡着，就认定"没有驱动者"、兜底替它收口。
    /// </summary>
    private static readonly Dictionary<ulong, long> _tempSeatBlockedSinceMs = new();

    /// <summary>
    /// 2026-11-28：`超距累计被跳过` 的去重键（`席位:回合`）—— 只在第一次说明"为什么没累计"，别每 100ms 刷。
    /// </summary>
    private static readonly HashSet<string> _tempSeatStallDeferredLogged = new();

    /// <summary>
    /// 战神被挡多久算"卡死"（毫秒）。正常排队/并发让路都在 1~4 秒内结束（10 战神局最坏 ~4 秒），
    /// 8 秒仍被同一条理由挡回 = 等下去不会自己好。
    /// </summary>
    private const long TempSeatSchedulingStallGraceMs = 8_000L;

    /// <summary>
    /// r370：全瓦库局「托管全部打完 ⇒ 自动收口」的观察窗起点（毫秒，0 = 未开始计时）。
    ///
    /// 观察窗的意义见 <see cref="AllWakuuAutoEndPolicy.QuietWindowMs"/>：条件第一次同时成立后先等 0.8 秒，
    /// 玩家这时想接管（点手牌 / 切人）还来得及；任一条判据掉回去就**立刻作废**（重新计时），
    /// 所以"刚打完最后一张"和"真的一直没事干"能被区分开。
    /// </summary>
    private static long _allWakuuQuietSinceMs;

    /// <summary>
    /// 上一次"判据全部成立"的时刻（毫秒）。
    ///
    /// 为什么要它：这条 tick 有好几个**早退**分支根本走不到判据（真人在手动打牌 / 有选牌屏 /
    /// 敌方回合 / 非出牌相位）。只靠"进入时复位"会漏掉这些分支 ⇒ 早退期间观察窗一直在偷偷计时，
    /// 早退结束那一 tick 就可能**立刻**收口（玩家刚放下最后一张牌就被收走回合）。
    /// 用"两次成立之间间隔超过 3 个 tick"来判定"观察窗已经断过"，比给每个早退分支各加一行复位可靠。
    /// </summary>
    private static long _allWakuuLastEligibleMs;

    /// <summary>观察窗所属的回合号 / 战斗身份：换回合或换战斗都必须作废（回合号只在战斗内有效）。</summary>
    private static int _allWakuuQuietRound = -1;
    private static int _allWakuuQuietCombatIdentity = int.MinValue;

    /// <summary>已经排了一次延后收口，别在同 100ms 里叠第二条（`PlayerCmd.EndTurn` 会同步跑完 turn-end）。</summary>
    private static bool _allWakuuAutoEndDeferred;

    /// <summary>本战斗内每种"被挡回原因"只打一条（大多数局根本不是全瓦库，否则会每 2 秒刷一行）。</summary>
    private static readonly HashSet<AllWakuuAutoEndBlockReason> _allWakuuBlockLoggedReasons = new HashSet<AllWakuuAutoEndBlockReason>();

    /// <summary>
    /// r415：延后收口那一步的早退原因，本战斗内每种只打一条。
    /// 之前这四条分支是静默 `return` ⇒ 日志里只有「进入观察窗」没有「自动收口」，
    /// 分不清是"没触发"还是"触发了又被哪个条件挡回去"（r414 实机 15 次进窗、0 次收口就是这么藏住的）。
    /// </summary>
    private static readonly HashSet<string> _allWakuuExecuteSkipLoggedReasons = new HashSet<string>();

    /// <summary>实机锚点用的固定 source（验证契约里按它 grep）。</summary>
    private const string AllWakuuAutoEndSource = "all-wakuu-exhausted-auto-end";

    /// <summary>改进-1 跳过回合开始抽牌演出的日志去重（战斗场次变化时清空）。</summary>
    private static readonly HashSet<string> _skipDrawAnimLogged = new HashSet<string>();
    private static int _skipDrawAnimCombatIdentity = int.MinValue;

    public static LocalMultiSessionState SessionState => Session;

    public static void OnRunLaunched(RunState runState)
    {
        // R5 第一批：进局复位自检 —— 此刻"上一局"的静态状态本该已被 OnRunCleanup 清空（有残留即点名）。
        ReportResetResiduals("进局");
        // 席位显示名（botN）的日志去重表（2026-11-18 §排期 6，纯日志用途）。
        LocalSeatLabels.ResetLogDedupe("run-launched");
        // 抓牌档位（2026-11-19）：每位瓦库本局的「第几次卡牌奖励」计数绝不跨局残留。
        LocalWakuuCardRewardCounter.Reset("run-launched");
        LocalWakuuRelicLocalization.Initialize();
        LocalWakuuRestSiteLocalization.Initialize();
        LocalWakuuUniteLocalization.Initialize();
        LocalWakuuRefineLocalization.Initialize();
        // ④ 瓦库的爹：本地化在 mod 初始器里 LocManager 还没就绪 ⇒ 每次进局重试；
        // 同时校验三张占位牌与遗物是否真的挂进了事件池（登记发生在游戏初始化前，那时读不了池）。
        LocalWakuuDaddyLocalization.Initialize();
        WakuuDaddyContentProbe.VerifyContent();
        // 战灵召唤（原 ④「地狱战神」）：同样的"每次进局重试本地化"（LocManager 在 mod 初始器时还没就绪）。
        LocalWakuuHellwarLocalization.Initialize();
        // 四权之神（2026-12-04）：同上（遗物 / 三色 buff / 休息处选项都靠运行期注入）。
        LocalWakuuFourElementsLocalization.Initialize();
        // 第三方交互守卫（LexNinja2）：它的程序集常晚于本 mod 的 PatchAll ⇒ 每次进局重试挂载。
        LexNinja2KelaTurnEndGuardPatch.TryApplyLate();
        try
        {
            LocalWakuuAutopilotConfig.Reload("run-launched");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"瓦库托管配置加载异常(已忽略): {exception.Message}");
        }

        // 预设战神 v2（r269）：每局重读 hellwar_presets.json —— 玩家中途改文件，下一局生效。
        try
        {
            LocalHellwarPresetStore.Reload("run-launched");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"战神预设表加载异常(已忽略): {exception.Message}");
        }

        // 联机机器人（Co-op Bots）席位：重读配置 → 三态互斥收敛 → 对本局真实席位逐席接管。
        // 必须在 GrantWakuuRelicsAsync 之前：冲突席位的瓦库登记要先摘掉，免得又发一次瓦库形态遗物。
        CoopBotsSeatRuntime.ApplyOnRunLaunch(runState);

        // R3：席位身份统一入口的实时自检（三态互斥 / 孤儿驱动席位 / 重复 id / 主席位是否在表内）。
        // 这条日志同时是"新入口确实在跑"的实机锚点。
        SeatRegistry launchSeats = LocalSeatSource.CurrentSeats();
        if (launchSeats.Conflicts.Count == 0)
        {
            LocalMultiControlLogger.Info(
                $"会话席位自检通过: seats={string.Join(",", launchSeats.LocalSeatIds)}, primary={launchSeats.PrimarySeatId}");
        }
        else
        {
            LocalMultiControlLogger.Warn($"会话席位自检发现问题: {launchSeats.DescribeConflicts()}");
        }

        // SL（读档重玩）造成的重复记录由「写时幂等」消除（r120，见 WakuuPersonalDedupe）——
        // 原来在进局时按"存档点 mtime"回滚的思路已废弃（读档动作本身会刷新 mtime，判据恒失效）。

        try
        {
            LocalWakuuSafetyNet.EnsureTicker();
        }
        catch (Exception exception)
        {
            // 安全网挂载失败不能影响开局/读档主流程。
            LocalMultiControlLogger.Warn($"安全网挂载异常(已忽略): {exception.Message}");
        }

        LocalMultiControlLogger.Info(
            $"检测到 RunManager.Launch，开始初始化本地多控会话。 players={runState.Players.Count}, floor={runState.TotalFloor}");
        if (LocalSelfCoopContext.IsEnabled)
        {
            RunManager.Instance.CombatStateSynchronizer.IsDisabled = true;
            LocalMultiControlLogger.Info("本地双人模式已禁用战斗同步等待，避免单进程回环阻塞。");
        }

        Session.InitializeFromRunState(runState);
        if (Session.CurrentControlledPlayerId.HasValue)
        {
            // r473（原地读档）：此时**旧局的 UI 节点还在**（没有经过主菜单），个别刷新可能踩到上一局的
            // 事件 / 商店 / 战斗节点。这一条只影响"进局那一刻的前台 UI 刷新"，不该把整个读档流程带崩
            // （实机就是这里抛 `ArgumentOutOfRangeException` ⇒ 原地读档整条退回主菜单那一趟）。
            // 首个房间由 `LoadIntoLatestMapCoord` 建好之后，切一次席位即可完整重建 UI。
            try
            {
                ApplyControlContext("run-launched");
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn(
                    $"进局应用控制上下文失败（继续进局；切一次席位可重建前台 UI）: {exception}");
            }
        }
        else
        {
            LocalMultiControlLogger.Info("当前运行未启用本地多控会话。");
        }

        // r83：重置托管遗物兜底状态；若上一局/读档前遗物被第三方效果移除，本次会重新补发。
        LocalWakuuRelicRuntime.ResetTakeoverFallbackState();
        TaskHelper.RunSafely(GrantWakuuRelicsAsync(runState));
        // r227：④「瓦库的爹」—— 开关开时给**真人席位**发一件（瓦库席位不发；已持有则跳过）。
        TaskHelper.RunSafely(GrantWakuuDaddyRelicAsync(runState));
        // Phase 1：战灵召唤（原 ④「地狱战神」）—— 同样的"只发真人席位"口径。
        TaskHelper.RunSafely(GrantHellwarEarringAsync(runState));
        // 四权之神（2026-12-04）—— 同样的"只发真人席位"口径。
        TaskHelper.RunSafely(GrantFourElementsRelicAsync(runState));
    }

    public static void OnRunCleanup()
    {
        // 局都清了，读档窗口没有存在的理由（防止它遮住守卫后续的清理职责）。
        LocalSelfCoopContext.CloseLoadReplayWindow("run-cleanup");
        Session.Reset("RunManager.CleanUp");
        // 席位显示名（botN）的日志去重表（2026-11-18 §排期 6，纯日志用途）。
        LocalSeatLabels.ResetLogDedupe("run-cleanup");
        // 抓牌档位（2026-11-19）：同上，退局复位。
        LocalWakuuCardRewardCounter.Reset("run-cleanup");
        // 战灵召唤 Phase 0 POC：退局兜底 —— 临时席位与"本场已生成"标记绝不跨局残留。
        HellwarPocRuntime.ResetForRun("RunManager.CleanUp");
        // 战灵召唤 Phase 2：退局兜底 —— 在册战神 / 临时席位登记 / "本回合已弹过选择"标记 / 战斗内计数预算一并复位。
        HellwarSummonCombatRuntime.ResetForRun("RunManager.CleanUp");
        // 四权之神：退局兜底 —— 在册分身登记 / 在途生成标记一并复位。
        FourElementsCloneFactory.ResetRun("[四权之神]", "RunManager.CleanUp");
        // 四权之神 · 血量召唤（方案 3）：退局兜底 —— 防重入与按钮探针缓存复位。
        LocalWakuuFourElementsSummon.ResetForRun("RunManager.CleanUp");
        _wakuuAutoEndIssued.Clear();
        _allPlayersAutoEndedRounds.Clear();
        WakuuRoundSwitchLedger.Reset();
        WakuuTurnEndOrigin.ResetForCombat();
        _lastAutoEndCombatIdentity = -1;
        _pendingManualEndTurnPlayerId = null;
        _pendingManualEndTurnRound = -1;
        // R5-4：两张诊断窗口（看门狗调度 / 流程阻塞信号）的复位收进台账的一处 Reset（口径与原 9 行逐字一致）。
        RuntimeDiagnosticsLedger.Reset("run-cleanup");
        // R5 第一批：补齐 5 处**战斗级**诊断 / 节流状态的退局复位 —— 原来只在"换战斗"时清
        // （`RefreshAutoEndTrackingForCombat`），退局后仍带着上一局的残余（只影响日志去重与节流，不影响玩法）。
        _skipDrawAnimLogged.Clear();
        _skipDrawAnimCombatIdentity = int.MinValue;
        _combatEnergyDiagKeys.Clear();
        _lastEndTurnReconcileAttemptMs = 0L;
        _endTurnReconcileLogCount = 0;
        // r282 性能优化新增的两个节流点 + 逐帧开销探针（退局后不该带着上一局的窗口）。
        _lastEndTurnReconcileCheckMs = 0L;
        _lastHeavyAutoEndTickMs = 0L;
        // 0.113：战斗结束卡住自愈的记账（跨局必须复位，否则下一局同 CombatId 哈希会误判"已补过"）。
        _lastCombatEndStallNudgeMs = 0L;
        _combatEndNudgedCombatId = int.MinValue;
        _hostedPlayableCache.Clear();
        _tickPlayableMemo.Clear();
        _tickPlayableMemoAtMs = 0L;
        _tickPlayableMemoRound = -1;
        // r358：战神"调度被挡"的计时（跨局必须清，否则上一局的计时会让新局的战神一入场就被兜底收口）。
        _tempSeatBlockedSinceMs.Clear();
        // 2026-11-28：让开计时的去重键同样是跨局记账。
        _tempSeatStallDeferredLogged.Clear();
        // r370：全瓦库自动收口的观察窗与被挡日志去重（退局后一律从头算）。
        ResetAllWakuuAutoEndState();
        LocalPerfProbe.Reset("run-cleanup");
        LocalMerchantInventoryRuntime.Clear();
        // r394：极速商店自动购买的「本店已跑过」「本局诅咒遗物次数」都是跨店/跨席位的记账，退局必须清。
        LocalWakuuBlitzShopAuto.Reset("run-cleanup");
        // r398：变化牌登记表（"变化成指定一张牌 ⇒ 按消耗牌处理"）按局累积的实例引用，退局必须清。
        WakuuTransformReplacementRegistry.Clear("run-cleanup");
        LocalMultiControl.Scripts.Patch.GameActionCanceledNoiseFilterPatch.Reset("run-cleanup");
        LocalRestSiteSeatBubble.Reset("run-cleanup");
        // 瓦库四功能 · 我们联合：「本场战斗已发动」的记忆与流程中的防重入标记（R5 生命周期契约）。
        LocalWakuuUniteRuntime.ResetForRun("run-cleanup");
        // ④ 瓦库的爹：三张牌的「本回合」登记处（集火目标 + 合体链接）。中途退战斗不走清空路径
        // ⇒ 必须在这里兜住，否则残留链接会在下一局同 NetId 的席位对上"复活"（r230 判读日志时发现）。
        WakuuDaddyCombatState.ResetForRun("run-cleanup");
        // 立绘站位探针的采样快照（r215 诊断用）。
        LocalCreaturePositionProbe.Reset("run-cleanup");
        // r358：出牌作用域租约必须先于探针复位 —— 探针的"有作用域在飞就不清栈"判据也读它，
        // 带着上一局泄漏的条数进去，栈残留就永远自愈不了（2026-11-15 实机：rawInFlight=4 / stack=0）。
        LocalWakuuRelicRuntime.ResetSelectorScopeLeases("run-cleanup");
        LocalWakuuRelicRuntime.ProbeAndRecoverSelectorStack("run-cleanup", allowRecover: true);
        // 0.113：原版删掉了 `CardSelectCmd.Reset()`（选择器栈改由各 scope 自己清），
        // 因此归属者注册表改在这里清 —— 否则被卡住的异步链泄漏的条目会跨局残留。
        int clearedSelectorOwners = WakuuSelectorRegistry.Reset();
        if (clearedSelectorOwners > 0)
        {
            LocalMultiControlLogger.Info($"运行清理：已清空瓦库选择器归属注册表（{clearedSelectorOwners} 条）");
        }
        // 联机机器人席位：退局释放（只放本 mod 接管过的那些；CB 的接管集合是进程内静态的，不清会跨局残留）。
        CoopBotsSeatRuntime.ReleaseOnRunCleanup();
        LocalSelfCoopContext.Disable("RunManager.CleanUp");
        LocalMultiControlLogger.Info("RunManager.CleanUp 后已完成本地多控会话清理。");
        // R5 第一批：退局复位自检（正常路径必须"无残留"；有残留即点名）。
        ReportResetResiduals("退局");
    }

    /// <summary>
    /// R5 第一批：复位自检 —— 在**进局**（`RunManager.Launch` 之前）与**退局**（`RunManager.CleanUp` 之后）
    /// 两个时刻断言"本 mod 的局级 / 战斗级静态状态已清空"。
    ///
    /// 判据在 <see cref="ResetResidualPolicy"/>（纯逻辑、可单测），这里只负责取快照与打日志。
    /// **行为零变化**（只读状态 + 打日志）：目的是给"跨局残留"这一族问题（会话残留 / 幽灵弹层 / 守卫卡住）
    /// 一个可跨会话对比的观测点 —— 漏清一项就会在这两行里被点名，而不是等玩家遇到上一局的残留。
    /// </summary>
    private static void ReportResetResiduals(string moment)
    {
        ResetResidualSnapshot snapshot = new ResetResidualSnapshot
        {
            WakuuAutoEndIssued = _wakuuAutoEndIssued.Count,
            AllPlayersAutoEndedRounds = _allPlayersAutoEndedRounds.Count,
            SkipDrawAnimLogged = _skipDrawAnimLogged.Count,
            CombatEnergyDiagKeys = _combatEnergyDiagKeys.Count,
            LastAutoEndCombatIdentitySet = _lastAutoEndCombatIdentity != -1,
            SkipDrawAnimCombatIdentitySet = _skipDrawAnimCombatIdentity != int.MinValue,
            PendingManualEndTurnSet = _pendingManualEndTurnPlayerId.HasValue || _pendingManualEndTurnRound != -1,
            LastEndTurnReconcileAttemptSet = _lastEndTurnReconcileAttemptMs != 0L,
            EndTurnReconcileLogCount = _endTurnReconcileLogCount,
            WatchdogScheduleRejectCounts = RuntimeDiagnosticsLedger.WatchdogRejectCount,
            WatchdogScheduleWindowStarted = RuntimeDiagnosticsLedger.WatchdogWindowStarted,
            WatchdogScheduleSuccessCount = RuntimeDiagnosticsLedger.WatchdogSuccessCount,
            WatchdogScheduleLastTargetSet = RuntimeDiagnosticsLedger.WatchdogLastTargetSet,
            FlowBlockSignalCounts = RuntimeDiagnosticsLedger.FlowSignalCount,
            FlowBlockSignalDedupeRoundPlayer = RuntimeDiagnosticsLedger.FlowDedupeCount,
            FlowBlockSignalWindowStarted = RuntimeDiagnosticsLedger.FlowWindowStarted,
        };

        IReadOnlyList<string> residuals = ResetResidualPolicy.FindResiduals(snapshot);
        if (residuals.Count == 0)
        {
            LocalMultiControlLogger.Info($"{moment}复位自检: {ResetResidualPolicy.Describe(residuals)}");
            return;
        }

        LocalMultiControlLogger.Warn($"{moment}复位自检发现残留: {ResetResidualPolicy.Describe(residuals)}");
    }

    public static void SwitchNextControlledPlayer(string source)
    {
        if (!RunManager.Instance.IsInProgress)
        {
            return;
        }

        // 占卜进行中禁止切换：切走后完成回调会因 owner 与本地玩家不符而失败，事件卡死（软锁）
        if (CrystalSphereMirrorRuntime.HasActiveDivinationOverlay())
        {
            LocalMultiControlLogger.Info($"占卜小游戏进行中，已忽略切换请求: source={source}");
            return;
        }

        // 假商人药水投掷结算进行中禁止切换：界面节点正在播台词动画，重建房间会丢失战斗就绪信号
        if (FoulPotionOnUsePatch.IsThrowInProgress)
        {
            LocalMultiControlLogger.Info($"假商人药水投掷结算进行中，已忽略切换请求: source={source}");
            return;
        }

        if (CombatManager.Instance.IsInProgress)
        {
            // 风险点：战斗中如果按“会话顺序”盲切，可能切到不在当前 CombatState 的角色，
            // 进而触发手牌UI与动作队列 owner 不一致，表现为“无法出牌/切到空角色”。
            if (!CanSwitchDuringCombat(source))
            {
                return;
            }

            if (TrySwitchCombatPlayer(next: true, source))
            {
                NoteManualSwitchToWakuu(source);
                return;
            }
        }

        if (Session.SwitchNextPlayer())
        {
            ApplyControlContext(source);
            NoteManualSwitchToWakuu(source);
        }
    }

    /// <summary>
    /// 手动切**到**瓦库角色时，把本回合登记为「已处理过」，避免自动化立刻以
    /// 「瓦库角色无牌可出」把玩家弹回自己（r103）。
    ///
    /// 实机现象：战斗开始前停在瓦库视角 → 进战斗后第一次切角色会被立刻弹回自己
    /// （只看到一次刷新动画），第二次才停住——因为弹回本身是按「每回合一次」登记的，
    /// 第一次弹回把名额用掉了，第二次才没人再弹。这里把「用户手动选择了瓦库」
    /// 也视为该名额已用掉，从第一次起就不再弹。
    /// 只在「该瓦库当刻**托管口径**确实没有可出的牌」时登记：有牌可出的情况下自动化本来也不会切走，
    /// 不该抢掉本回合的名额。
    ///
    /// 🆕 2026-12-01（r429 复发，两处修正）：
    /// ① **入口白名单补全** —— 原来只认 `hotkey` / `player-state`，从「战斗界面 Ping 上下按钮」
    ///    （`combat-ui-*`）或手柄切过去时不登记 ⇒ 同样被弹回。改为
    ///    <see cref="WakuuManualSwitchSourcePolicy"/> 统一判"是不是玩家手动按的"。
    /// ② **判据与自动切走同源** —— 原来用裸 `card.CanPlay()`；冰淇淋 / 佩尔之泪的"保留能量"
    ///    让托管口径变成"无牌可打"而裸 `CanPlay()` 仍为真 ⇒ 手动切过去不登记 ⇒ 下一个 tick 弹回。
    ///    现在改用 <see cref="LocalWakuuRelicRuntime.HasHostedPlayableCards"/>（与
    ///    `TryAutoSwitchFromWakuuWhenAllWakuuNoPlayableCards` 完全同一口径）。
    /// </summary>
    private static void NoteManualSwitchToWakuu(string source)
    {
        if (!WakuuManualSwitchSourcePolicy.IsManualSwitchSource(source))
        {
            return;
        }

        if (!LocalSelfCoopContext.IsEnabled || !CombatManager.Instance.IsInProgress)
        {
            return;
        }

        ulong playerId = Session.CurrentControlledPlayerId ?? LocalContext.NetId ?? 0UL;
        if (playerId == 0UL || !LocalSelfCoopContext.IsWakuuEnabled(playerId))
        {
            return;
        }

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        CombatState? combatState = combatUi != null ? TryGetCombatState(combatUi) : null;
        if (combatState == null)
        {
            return;
        }

        Player? player = combatState.GetPlayer(playerId);
        if (player == null)
        {
            return;
        }

        // ⚠ 判据必须与"自动切走"那两条**同源**（`HasHostedPlayableCards`）。原来这里用裸
        // `CanPlay()`，2026-12-01 r429 实机就栽在这上面：冰淇淋 / 佩尔之泪的"保留能量"让
        // 托管口径变成"无牌可打"，而裸 `CanPlay()` 仍为真 ⇒ 手动切到瓦库不登记名额 ⇒ 同一个
        // tick 立刻把它弹回真人 ⇒ 现象"每回合第一次切视角等于没切，第二次才停住"。
        if (LocalWakuuRelicRuntime.HasHostedPlayableCards(player, combatState.RoundNumber))
        {
            return;
        }

        RefreshAutoEndTrackingForCombat(combatState);
        if (WakuuRoundSwitchLedger.MarkSwitched(BuildWakuuSwitchRoundKey(combatState.RoundNumber)))
        {
            LocalMultiControlLogger.Info(
                $"手动切到瓦库角色，本轮不再因「无牌可出」自动切走: player={playerId}, "
                + $"round={combatState.RoundNumber}, source={source}");
        }
    }

    public static void SwitchPreviousControlledPlayer(string source)
    {
        if (!RunManager.Instance.IsInProgress)
        {
            return;
        }

        // 占卜进行中禁止切换（风险同 SwitchNextControlledPlayer）
        if (CrystalSphereMirrorRuntime.HasActiveDivinationOverlay())
        {
            LocalMultiControlLogger.Info($"占卜小游戏进行中，已忽略切换请求: source={source}");
            return;
        }

        // 假商人药水投掷结算进行中禁止切换（风险同 SwitchNextControlledPlayer）
        if (FoulPotionOnUsePatch.IsThrowInProgress)
        {
            LocalMultiControlLogger.Info($"假商人药水投掷结算进行中，已忽略切换请求: source={source}");
            return;
        }

        if (CombatManager.Instance.IsInProgress)
        {
            // 风险点同上；战斗内必须按当前 CombatState 的双角色互切。
            if (!CanSwitchDuringCombat(source))
            {
                return;
            }

            if (TrySwitchCombatPlayer(next: false, source))
            {
                NoteManualSwitchToWakuu(source);
                return;
            }
        }

        if (Session.SwitchPreviousPlayer())
        {
            ApplyControlContext(source);
            NoteManualSwitchToWakuu(source);
        }
    }

    public static void SwitchControlledPlayerTo(ulong playerId, string source)
    {
        if (!RunManager.Instance.IsInProgress)
        {
            return;
        }

        if (Session.TrySetCurrentPlayer(playerId))
        {
            ApplyControlContext(source);
            NoteManualSwitchToWakuu(source);
        }
    }

    /// <summary>
    /// 小键盘「切到第 N 号席位」（2026-11-18 §排期 5）：判定在
    /// <see cref="SeatHotkeyPolicy"/>（纯逻辑，可单测），切换复用与 Tab 循环**同一条链**
    /// （<c>Session.TrySetCurrentPlayer</c> + <see cref="ApplyControlContext"/>）。
    ///
    /// <para>守卫与循环键**完全同源**：占卜小游戏 / 假商人药水投掷 / 战斗内出牌·选牌中都不许切
    /// （切走后 owner 与上下文不符会软锁，见 <see cref="SwitchNextControlledPlayer"/> 的注释）。
    /// 战斗中额外要求目标席位**这一场确实在战斗里**（逃跑 / 阵亡的席位切过去会让手牌 UI 与动作队列
    /// owner 不一致）；另外**任何选牌在飞**（原版 <c>FromSimpleGrid</c> 这类弹层手牌并不进入选牌态）
    /// 也一律不切，否则选牌结果会挂到换过去的那个席位身上。</para>
    /// </summary>
    public static SeatHotkeyResult SwitchControlledPlayerToSeat(int seatNumber, string source)
    {
        if (!RunManager.Instance.IsInProgress)
        {
            return SeatHotkeyResult.Of(SeatHotkeyStatus.RunNotInProgress, seatNumber);
        }

        int seatCount = Session.OrderedPlayerIds.Count;

        // 守卫①占卜进行中禁止切换（风险同 SwitchNextControlledPlayer）。
        if (CrystalSphereMirrorRuntime.HasActiveDivinationOverlay())
        {
            LocalMultiControlLogger.Info(
                $"占卜小游戏进行中，已忽略数字键切人: seat={seatNumber}, source={source}");
            return SeatHotkeyResult.Of(SeatHotkeyStatus.BlockedByMinigame, seatNumber, seatCount);
        }

        // 守卫②假商人药水投掷结算进行中禁止切换（风险同 SwitchNextControlledPlayer）。
        if (FoulPotionOnUsePatch.IsThrowInProgress)
        {
            LocalMultiControlLogger.Info(
                $"假商人药水投掷结算进行中，已忽略数字键切人: seat={seatNumber}, source={source}");
            return SeatHotkeyResult.Of(SeatHotkeyStatus.BlockedByMinigame, seatNumber, seatCount);
        }

        // 守卫③战斗内：出牌 / 选牌 / 非玩家相位一律不切（与循环键同一道门）。
        List<ulong>? combatSeatIds = null;
        if (CombatManager.Instance.IsInProgress)
        {
            if (!CanSwitchDuringCombat(source))
            {
                return SeatHotkeyResult.Of(SeatHotkeyStatus.BlockedByCombatBusy, seatNumber, seatCount);
            }

            CombatState? combatState = NCombatRoom.Instance?.Ui is { } combatUi ? TryGetCombatState(combatUi) : null;
            if (combatState == null)
            {
                return SeatHotkeyResult.Of(SeatHotkeyStatus.BlockedByCombatBusy, seatNumber, seatCount);
            }

            // 只有"这一场真的在场且活着"的本地席位才允许切过去。
            combatSeatIds = combatState.Players
                .Where((player) => LocalSeatSource.IsLocalSeat(player.NetId))
                .Where((player) => player.Creature?.IsAlive == true)
                .Select((player) => player.NetId)
                .Distinct()
                .ToList();
        }

        // 守卫④任何"选牌在飞"都不切：原版 FromSimpleGrid 这类选牌弹层打开时手牌并没有 `IsInCardSelection`
        // （战斗内那道门挡不住），而此时换 owner ⇒ 选牌结果会挂到错的人身上（同族风险见 r358 租约泄漏）。
        if (HasAnyCardSelectorInFlight())
        {
            LocalMultiControlLogger.Info(
                $"有选牌正在进行中，已忽略数字键切人: seat={seatNumber}, source={source}");
            return SeatHotkeyResult.Of(SeatHotkeyStatus.BlockedByCardSelection, seatNumber, seatCount);
        }

        SeatHotkeyResult result = SeatHotkeyPolicy.Resolve(
            seatNumber,
            runInProgress: true,
            LocalSelfCoopContext.IsEnabled,
            Session.IsInitialized,
            Session.OrderedPlayerIds,
            Session.CurrentControlledPlayerId,
            combatSeatIds);

        if (result.Status != SeatHotkeyStatus.Ok)
        {
            if (result.Status != SeatHotkeyStatus.AlreadyCurrent
                && result.Status != SeatHotkeyStatus.LocalCoopDisabled)
            {
                LocalMultiControlLogger.Info(
                    $"数字键切人未执行: seat={seatNumber}, status={result.Status}, "
                    + $"seats={result.SeatCount}, source={source}");
            }

            return result;
        }

        if (!Session.TrySetCurrentPlayer(result.PlayerId))
        {
            LocalMultiControlLogger.Warn(
                $"数字键切人失败: seat={seatNumber}, player={result.PlayerId}, source={source}");
            return SeatHotkeyResult.Of(SeatHotkeyStatus.OutOfRange, seatNumber, result.SeatCount, result.PlayerId);
        }

        ApplyControlContext(source);
        NoteManualSwitchToWakuu(source);
        LocalMultiControlLogger.Info(
            $"数字键切人: seat={seatNumber}, player={result.PlayerId}, seats={result.SeatCount}, source={source}");
        return result;
    }

    /// <summary>
    /// 是否有选牌选择器在飞（原版选牌弹层 / 托管作用域）。反射面缺失时**返回 false（开放）** ——
    /// 宁可让玩家照常切人，也不要因为一次上游改名把整条数字键切人静默废掉。
    /// </summary>
    private static bool HasAnyCardSelectorInFlight()
    {
        try
        {
            return WakuuSelectorStackAccess.SnapshotEntries().Count > 0;
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"读取选择器栈失败（数字键切人按「没有选牌在飞」处理）: "
                + $"{exception.GetType().Name}: {exception.Message}");
            return false;
        }
    }

    private static long _lastDepartedForegroundCheckMs;

    private const long DepartedForegroundCheckIntervalMs = 400L;

    private static string _lastDepartedForegroundNotice = string.Empty;

    /// <summary>
    /// 前台席位「已离场 / 已死亡」时，自动把前台交给仍在战斗的本地席位（2026-11-12，r348）。
    ///
    /// <para>为什么必须做：角色被【烟雾弹】之类效果 `CreatureCmd.Escape` 移出战斗后，
    /// `LocalContext` 的"我是谁"仍钉着它 ⇒ ① 界面停在离场角色的空手牌上；
    /// ② 战斗结算时原版 `CombatManager.EndCombatInternal` 调 `LocalContext.GetMe(combatState)`
    /// 直接抛 `InvalidOperationException: Local player not found in combat`
    /// （实测 `logs-archive\godot__20261111-210157__r347.log` L11378/L11386）⇒ 胜利结算被打断、
    /// 看门狗一路 `invalid-combat-state`、只能 ESC 重启房间。</para>
    ///
    /// <para>判据只问数据层"这个席位还在不在战斗里"（`ContainsCreature` + `IsAlive`）：
    /// 逃跑与死亡在原版都会把 Creature 从 `CombatState` 摘掉，一条判据同时覆盖两种。</para>
    /// </summary>
    public static void SwitchAwayFromDepartedForeground(string source)
    {
        try
        {
            if (!LocalSelfCoopContext.IsEnabled
                || !RunManager.Instance.IsInProgress
                || !CombatManager.Instance.IsInProgress)
            {
                return;
            }

            long nowMs = (long)Time.GetTicksMsec();
            if (nowMs - _lastDepartedForegroundCheckMs < DepartedForegroundCheckIntervalMs)
            {
                return;
            }

            _lastDepartedForegroundCheckMs = nowMs;

            // 占卜小游戏开着时切人会软锁（见 SwitchNextControlledPlayer 的同款注释）。
            if (CrystalSphereMirrorRuntime.HasActiveDivinationOverlay())
            {
                return;
            }

            NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
            CombatState? combatState = combatUi == null ? null : TryGetCombatState(combatUi);
            if (combatState == null)
            {
                return;
            }

            ulong foreground = LocalSeatSource.ForegroundSeatId();
            if (foreground == 0UL)
            {
                return;
            }

            Player? current = combatState.GetPlayer(foreground);
            if (current == null)
            {
                // 不在 `Players` 里（战神等临时席位）⇒ 不归这条管。
                return;
            }

            bool departed = current.Creature == null
                || !current.Creature.IsAlive
                || !combatState.ContainsCreature(current.Creature);
            if (!departed)
            {
                return;
            }

            IReadOnlyList<ulong> locals = LocalSelfCoopContext.LocalPlayerIds;
            ulong candidate = 0UL;
            foreach (ulong seatId in locals)
            {
                if (seatId == foreground)
                {
                    continue;
                }

                Player? player = combatState.GetPlayer(seatId);
                if (player?.Creature != null
                    && player.Creature.IsAlive
                    && combatState.ContainsCreature(player.Creature))
                {
                    candidate = seatId;
                    break;
                }
            }

            if (candidate == 0UL)
            {
                string notice = $"foreground={foreground}";
                if (notice != _lastDepartedForegroundNotice)
                {
                    _lastDepartedForegroundNotice = notice;
                    LocalMultiControlLogger.Warn(
                        $"前台席位已离场，但没有可接手的本地席位（全部离场/死亡）: {notice}, source={source}");
                }

                return;
            }

            _lastDepartedForegroundNotice = string.Empty;
            LocalMultiControlLogger.Info(
                $"前台席位已离场（逃跑/死亡）⇒ 自动切到仍在战斗的席位: {foreground} -> {candidate}, source={source}");
            // 切人会重建战斗 UI（重活），排到下一帧执行，别压在这一帧的 _Process 里。
            Callable.From(() => SwitchControlledPlayerTo(candidate, "foreground-departed:" + source)).CallDeferred();
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"前台离场自动切人失败: {exception.Message}");
        }
    }

    public static void TryRunPendingEventAutoSwitch(string source)
    {
        if (!LocalSelfCoopContext.TryConsumePendingEventAutoSwitch())
        {
            return;
        }

        SwitchNextControlledPlayer(source);
    }

    public static void TryAutoEndTurnForRelicControlledPlayer()
    {
        if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress)
        {
            return;
        }

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        if (combatUi == null)
        {
            return;
        }

        NPlayerHand hand = combatUi.Hand;
        if (hand.InCardPlay || hand.IsInCardSelection || (NTargetManager.Instance?.IsInSelection ?? false))
        {
            return;
        }

        CombatState? combatState = TryGetCombatState(combatUi);
        if (combatState == null)
        {
            return;
        }

        // r282：**重活节流**（见 HeavyAutoEndTickIntervalMs）—— 从这个位置开始（R8 联坐检查、战神收口、
        // 逐席位扫手牌判"还有能打的吗"、逐个调度看门狗）开销都随"席位 × 手牌"放大，
        // 战神一多就是十几席 × 十几张牌的扫描。100ms 一次对调度语义没有影响。
        long nowMs = (long)Time.GetTicksMsec();
        if (nowMs - _lastHeavyAutoEndTickMs < HeavyAutoEndTickIntervalMs)
        {
            return;
        }

        _lastHeavyAutoEndTickMs = nowMs;

        // Phase 4（R8）：绑主一死就收掉它的战神 —— **刻意放在"当前是玩家侧 / 队列在出牌相位"这两道门之前**：
        // 主人可能死在**敌方回合**，那时也得收（否则死掉那位玩家的战神会变成给队友白嫖的肉盾）。
        // 内部只做"绑主已死且战神还活着"的收口，条数少、每帧一次开销可忽略。
        long preludeStart = LocalPerfProbe.Begin();
        HellwarWarGodFactory.EnforceSummonerBond(combatState, "war-god-bond-tick");
        // Phase 4 观测锚点：战神"活着→死了"时各打一条（"被敌人打死"原本没有任何锚点）。
        HellwarWarGodFactory.LogWarGodDeaths(combatState);
        // 注：站位纠偏**不在 tick 里**（r305 的 400ms 轮询已被 r306 撤掉）——
        // 改成挂 `NCombatRoom.PositionPlayersAndPets` 的 Postfix（事件式，见 NCombatRoomFormationPatch）。

        if (combatState.CurrentSide != CombatSide.Player)
        {
            LocalPerfProbe.End(LocalPerfProbe.Slot.GatePrelude, preludeStart);
            return;
        }

        if (RunManager.Instance.ActionQueueSynchronizer.CombatState != ActionSynchronizerCombatState.PlayPhase)
        {
            LocalPerfProbe.End(LocalPerfProbe.Slot.GatePrelude, preludeStart);
            return;
        }

        RefreshAutoEndTrackingForCombat(combatState);
        TryConsumePendingWakuuAutoSwitch(combatState);
        LocalPerfProbe.End(LocalPerfProbe.Slot.GatePrelude, preludeStart);
        if (LocalManualPlayGuard.IsActive)
        {
            return;
        }

        // r286：**一次 tick 只算一遍**「每一席托管还有没有能打的牌」（本 tick 内是纯读，不会变）。
        // 三个消费点（战神空闲收口 / 自动切人 / 下面的调度循环）共用同一份结果 ——
        // 实测 10 战神局一个 5s 窗口里 "门-手牌扫描" 跑了 **363 次、吃掉 1.24s**（占整个门的 72%），
        // 其中约 2/3 是同一 tick 内的重复扫描（每张牌都要 `CanPlay()` → `Hook.ShouldPlay` →
        // `IterateHookListeners()`，后者每次都 `new List(玩家数×50)`）。
        Dictionary<ulong, bool> playableMemo = new();
        // r326：把本 tick 的结论**落到字段**，让「点结束回合」这条点击路径也能复用（见
        // TryManualEndTurnAutoCloseAllPlayers）。原来点击那一刻会**当场把整桌手牌重扫一遍**
        // （每席 `CanPlay()` → 62 个 mod 的 `ShouldPlay` 钩子），12 席实测单次尖峰 **111ms**
        //（2026-10-29 实机：用户「点结束回合特别卡」；探针 `门-手牌扫描 最大=111ms`）。
        _tickPlayableMemo.Clear();
        _tickPlayableMemoRound = combatState.RoundNumber;
        _tickPlayableMemoAtMs = (long)Time.GetTicksMsec();
        bool HasPlayableCached(Player candidate)
        {
            if (playableMemo.TryGetValue(candidate.NetId, out bool cached))
            {
                return cached;
            }

            // r326：**正在飞的那一席不用扫** —— 它此刻一定还有牌可打（正打着），而这也是缓存
            // 一直失效、整桌重扫的根源。省掉之后每帧扫描从 8~17ms 掉到接近 0（最坏单帧 111ms 的尖峰同源）。
            if (LocalWakuuRelicRuntime.HasPlayLoopInFlight(candidate.NetId, PlayLoopInFlightTrustMs))
            {
                playableMemo[candidate.NetId] = true;
                _tickPlayableMemo[candidate.NetId] = true;
                return true;
            }

            // r288：跨 tick 复用 —— 只要"回合号 / 能量 / 手牌张数 / 手牌实例哈希"没变且未超 TTL，
            // 就直接用上次结果，省掉一次全手牌 `CanPlay()`（钩子遍历）。见 HostedPlayableCacheTtlMs 的注释。
            CardPile? handPile = PileType.Hand.GetPile(candidate);
            int handCount = handPile?.Cards.Count ?? 0;
            long handSignature = 0L;
            if (handPile != null)
            {
                foreach (CardModel handCard in handPile.Cards)
                {
                    // 实例级哈希（CardModel 不是 GodotObject，没有 GetInstanceId；这里只要"同一实例稳定、换牌变动"）。
                    handSignature = unchecked((handSignature * 31)
                        + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(handCard));
                }
            }

            int energy = candidate.PlayerCombatState?.Energy ?? 0;
            long nowMs = (long)Time.GetTicksMsec();

            bool computed;
            if (_hostedPlayableCache.TryGetValue(candidate.NetId, out HostedPlayableCacheEntry entry)
                && entry.Round == combatState.RoundNumber
                && entry.Energy == energy
                && entry.HandCount == handCount
                && entry.Signature == handSignature
                && nowMs - entry.AtMs <= HostedPlayableCacheTtlMs)
            {
                computed = entry.Value;
            }
            else
            {
                long scanStartInner = LocalPerfProbe.Begin();
                computed = LocalWakuuRelicRuntime.HasHostedPlayableCards(candidate, combatState.RoundNumber);
                LocalPerfProbe.End(LocalPerfProbe.Slot.GateHandScan, scanStartInner);
                _hostedPlayableCache[candidate.NetId] = new HostedPlayableCacheEntry
                {
                    Round = combatState.RoundNumber,
                    Energy = energy,
                    HandCount = handCount,
                    Signature = handSignature,
                    AtMs = nowMs,
                    Value = computed,
                };
            }

            playableMemo[candidate.NetId] = computed;
            _tickPlayableMemo[candidate.NetId] = computed;
            return computed;
        }

        // Phase 3（R11）：战神（临时席位）由托管链出牌 —— 它自己不会 ready，
        // 手牌再无可出牌时在这里替它收口（否则「结束回合」门的分母永远多一个 ⇒ r244 那类卡死）。
        long idleStart = LocalPerfProbe.Begin();
        HellwarWarGodFactory.TryEndIdleWarGodTurns(
            combatState, "war-god-idle-tick", hasPlayableCards: HasPlayableCached);
        LocalPerfProbe.End(LocalPerfProbe.Slot.GateIdleWarGods, idleStart);

        long switchStart = LocalPerfProbe.Begin();
        TryAutoSwitchFromWakuuWhenAllWakuuNoPlayableCards(
            combatState, "wakuu-no-playable-cards-tick", HasPlayableCached);
        LocalPerfProbe.End(LocalPerfProbe.Slot.GateAutoSwitch, switchStart);

        bool anyWakuuPlayerHasPlayableCards = false;
        // r286：**同一 tick 只启动一个出牌循环** —— `TryScheduleWatchdog` 会同步跑到循环的第一个 await
        // （实测单次最大 96ms，其中大脑决策 22ms），10 个战神同时召唤、同时又都可出牌时会把一帧拉成近 1 秒。
        // 被挡下的席位下一 tick（100ms 后）自然轮到；已在飞的席位会被便宜地拒掉，不会饿死。
        int scheduledThisTick = 0;
        foreach (Player player in combatState.Players)
        {
            if (player?.Creature == null || !player.Creature.IsAlive)
            {
                continue;
            }

            // r283：**额外回合**只驱动参与者（`PlayersTakingExtraTurn` 名单；普通回合 = 全员）。
            // 非参与者这一回合没有行动权 —— 不替它出牌、也不替它收口（见 TurnParticipationPolicy）。
            // 顺带省掉"别人的额外回合里还去扫它整手牌"的无效开销。
            if (!TurnParticipationPolicy.CanDriveSeat(
                    currentSideIsPlayer: true,
                    isPartOfPlayerTurn: CombatManager.Instance.IsPartOfPlayerTurn(player)))
            {
                continue;
            }

            // r284：**先判是不是托管席位，再扫手牌** —— 真人自己 / 第三方 Bot 的扫描结果本来就没人用。
            if (!LocalWakuuRelicRuntime.IsAutoplayHosted(player))
            {
                continue;
            }

            // r263：**托管口径**的可出牌（把"需要目标却没目标"/"托管打它会抛"的牌剔掉）——
            // 否则一张托管打不了的牌会让这一席被每帧反复调度、每次都空转（r262 实机死锁的一环）。
            bool hasPlayableCards = HasPlayableCached(player);
            bool isTempSeat = LocalSelfCoopContext.IsTemporarySeat(player.NetId);

            // Phase 3：托管候选 = 持有接管遗物 **或临时席位（战神）**（见 LocalWakuuRelicRuntime.IsAutoplayHosted）。
            if (hasPlayableCards)
            {
                anyWakuuPlayerHasPlayableCards = true;
                if (scheduledThisTick >= 1)
                {
                    // 本 tick 名额用完了 —— 这是"让路"，不是被挡；不计入卡死计时（见 _tempSeatBlockedSinceMs）。
                    if (isTempSeat)
                    {
                        ClearTempSeatSchedulingStall(player.NetId);
                    }

                    continue;
                }

                long watchdogStart = LocalPerfProbe.Begin();
                bool scheduled = LocalWakuuRelicRuntime.TryScheduleWatchdog(
                    player, "combat-watchdog", out string reason, knownHasPlayableCards: true);
                RecordWatchdogScheduleResult(scheduled, reason, player.NetId, combatState.RoundNumber, "combat-watchdog");
                LocalPerfProbe.End(LocalPerfProbe.Slot.GateWatchdog, watchdogStart);
                if (scheduled)
                {
                    scheduledThisTick++;
                    if (isTempSeat)
                    {
                        ClearTempSeatSchedulingStall(player.NetId);
                    }
                }
                else if (isTempSeat)
                {
                    // r358：战神被"等下去也不会自己好"的理由挡回时开始计时；超时就兜底收口（否则回合推不动）。
                    NoteTempSeatSchedulingRejected(player, combatState, reason);
                }
            }
            else if (isTempSeat)
            {
                ClearTempSeatSchedulingStall(player.NetId);
            }
        }

        if (anyWakuuPlayerHasPlayableCards)
        {
            _allPlayersAutoEndedRounds.Remove(combatState.RoundNumber);
        }

        // r370：全瓦库局「托管全部打完 ⇒ 自动收口」。挂在**这条既有的 100ms 重活**里（与上面的
        // `HasPlayableCached` 同一个 tick、共用同一份扫描结果），不新开 `_Process`。
        long allWakuuStart = LocalPerfProbe.Begin();
        TryAutoEndWhenAllWakuuExhausted(combatState, HasPlayableCached);
        LocalPerfProbe.End(LocalPerfProbe.Slot.GateAllWakuuAutoEnd, allWakuuStart);
    }

    /// <summary>
    /// r370：全瓦库局「所有瓦库打完后自动结束回合」的观察窗 + 收口（用户 2026-11-16 原话：
    /// 「以后做全瓦库局所有瓦库打完自动结束回合」）。
    ///
    /// **为什么需要**：`TryEndAllPlayersWhenNoCards` 全仓只有两个调用点 —— 真人点「结束回合」
    /// （`manual-end-turn`）与"已经有人结束了回合"之后的兜底（`auto-end-turn-fallback`）。
    /// 全瓦库局没有真人会去点按钮 ⇒ 回合链停在原地（实测 4 席局 99 次收口里 96 次是真人点的）。
    ///
    /// **口径（四条，见 <see cref="AllWakuuAutoEndPolicy"/>）**：
    /// ① 判据 = 托管口径下全员无牌可打 + 无在飞出牌租约 + 无待作答选择器 + 没有该结束的席位；
    /// ② 范围：全瓦库局生效；有真人席位的局只在**真人都已结束回合**之后生效（2026-11-28 用户口径）；
    /// ③ 命中后只调 `TryEndAllPlayersWhenNoCards`（照走台账 + `WakuuTurnEndOrigin` 归因）；
    /// ④ 留 <see cref="AllWakuuAutoEndPolicy.QuietWindowMs"/> 观察窗，判据一掉回去就作废重算。
    /// </summary>
    private static void TryAutoEndWhenAllWakuuExhausted(CombatState combatState, Func<Player, bool> hasPlayableCards)
    {
        // 开关（设置页「全瓦库局打光后自动结束回合」，默认开）：关掉时连判据都不算，顺手清观察窗
        // —— 否则关掉期间它会继续偷偷计时，重新打开的那一 tick 立即可收（不是"刚打完"的语义）。
        if (!LocalWakuuAutopilotConfig.AllVakuuAutoEndTurn)
        {
            ResetAllWakuuQuietWindow();
            return;
        }

        long nowMs = (long)Time.GetTicksMsec();
        int combatIdentity = RuntimeHelpers.GetHashCode(combatState);
        if (_allWakuuQuietCombatIdentity != combatIdentity || _allWakuuQuietRound != combatState.RoundNumber)
        {
            // 换战斗 / 换回合：上一段的观察窗没有任何意义（回合号只在战斗内有效）。
            ResetAllWakuuQuietWindow();
        }

        DescribeAllWakuuTurn(combatState, hasPlayableCards, out AllWakuuTurnFacts facts);

        AllWakuuAutoEndBlockReason reason = AllWakuuAutoEndPolicy.Evaluate(new AllWakuuAutoEndInputs(
            LocalMultiEnabled: LocalSelfCoopContext.IsEnabled,
            RunInProgress: RunManager.Instance.IsInProgress,
            CombatInProgress: CombatManager.Instance.IsInProgress,
            SideIsPlayer: combatState.CurrentSide == CombatSide.Player,
            PlayPhase: RunManager.Instance.ActionQueueSynchronizer.CombatState == ActionSynchronizerCombatState.PlayPhase,
            ManualPlayGuardActive: LocalManualPlayGuard.IsActive,
            SelectionBusy: IsCombatUiInPickFlow() || (NOverlayStack.Instance?.ScreenCount ?? 0) > 0,
            PlayLoopInFlight: facts.PlayLoopInFlight,
            SelectorScopeInFlight: LocalWakuuRelicRuntime.SelectorScopeInFlight() > 0,
            AllAliveSeatsHosted: facts.AllSeatsHosted,
            AllHumanSeatsEndedTurn: facts.AllHumanSeatsEnded,
            NoHostedSeatHasPlayableCard: facts.NoPlayableCard,
            HasPendingSeatToEnd: facts.HasPendingSeat,
            AlreadyAutoEndedThisRound: _allPlayersAutoEndedRounds.Contains(combatState.RoundNumber)));

        if (!AllWakuuAutoEndPolicy.IsAllowed(reason))
        {
            ResetAllWakuuQuietWindow();
            LogAllWakuuBlockedOnce(reason, combatState, facts);
            return;
        }

        // 观察窗必须**连续**成立：上一次成立到现在隔了不止几个 tick ⇒ 中间一定被早退分支打断过，重新计时。
        const long streakGapMs = HeavyAutoEndTickIntervalMs * 3;
        if (_allWakuuQuietSinceMs <= 0L
            || _allWakuuLastEligibleMs <= 0L
            || nowMs - _allWakuuLastEligibleMs > streakGapMs)
        {
            _allWakuuQuietSinceMs = nowMs;
            _allWakuuQuietRound = combatState.RoundNumber;
            _allWakuuQuietCombatIdentity = combatIdentity;
            _allWakuuLastEligibleMs = nowMs;
            LocalMultiControlLogger.Info(
                $"全瓦库局托管已全部打完，进入观察窗（{AllWakuuAutoEndPolicy.QuietWindowMs}ms 后自动收口）: "
                + $"round={combatState.RoundNumber}, {facts.Detail}, source={AllWakuuAutoEndSource}");
            return;
        }

        _allWakuuLastEligibleMs = nowMs;

        if (!AllWakuuAutoEndPolicy.ShouldFire(_allWakuuQuietSinceMs, nowMs, AllWakuuAutoEndPolicy.QuietWindowMs))
        {
            return;
        }

        if (_allWakuuAutoEndDeferred)
        {
            return;
        }

        int quietMs = (int)Math.Min(int.MaxValue, nowMs - _allWakuuQuietSinceMs);
        _allWakuuAutoEndDeferred = true;
        // `PlayerCmd.EndTurn` 会**同步**跑完整个 turn-end 前缀（实测单次可达 702ms，见
        // `TryEndIdleWarGodTurns` 的注释）⇒ 绝不在 100ms 门里直接收，延后一帧再逐席复核。
        ResetAllWakuuQuietWindow();
        Callable.From(() => ExecuteAllWakuuAutoEnd(combatState, quietMs)).CallDeferred();
    }

    /// <summary>
    /// 延后执行的那一步：**重新**核对一遍环境与逐席状态（这中间可能有人出了牌 / 开了选牌屏 /
    /// 玩家手动接管），确认仍满足才调 `TryEndAllPlayersWhenNoCards`。
    /// </summary>
    private static void ExecuteAllWakuuAutoEnd(CombatState combatState, int quietMs)
    {
        _allWakuuAutoEndDeferred = false;
        try
        {
            if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress)
            {
                LogAllWakuuExecuteSkippedOnce(
                    "env-off",
                    combatState,
                    $"enabled={LocalSelfCoopContext.IsEnabled}, run={RunManager.Instance.IsInProgress}, "
                    + $"combat={CombatManager.Instance.IsInProgress}");
                return;
            }

            // 开关在延后这一帧里被关掉 ⇒ 放弃这次收口（设置页改动是立即生效的）。
            if (!LocalWakuuAutopilotConfig.AllVakuuAutoEndTurn)
            {
                LogAllWakuuExecuteSkippedOnce("switch-off", combatState, "allVakuuAutoEndTurn=false");
                return;
            }

            if (combatState.CurrentSide != CombatSide.Player
                || RunManager.Instance.ActionQueueSynchronizer.CombatState != ActionSynchronizerCombatState.PlayPhase)
            {
                LogAllWakuuExecuteSkippedOnce(
                    "phase-left",
                    combatState,
                    $"side={combatState.CurrentSide}, "
                    + $"sync={RunManager.Instance.ActionQueueSynchronizer.CombatState}");
                return;
            }

            // 这一帧里战斗可能已经换了一场（敌人全死 / 转场）⇒ 绝不能拿着上一场的 CombatState 去结束回合。
            NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
            CombatState? liveState = combatUi != null ? TryGetCombatState(combatUi) : null;
            if (liveState == null || !ReferenceEquals(liveState, combatState))
            {
                LogAllWakuuExecuteSkippedOnce(
                    "combat-swapped",
                    combatState,
                    liveState == null ? "live=null" : "live=其他场次");
                return;
            }

            if (LocalManualPlayGuard.IsActive || IsCombatUiInPickFlow() || (NOverlayStack.Instance?.ScreenCount ?? 0) > 0)
            {
                LocalMultiControlLogger.Info(
                    $"全瓦库局自动收口取消（延后期间有人接管 / 有选牌在飞）: round={combatState.RoundNumber}, "
                    + $"manual={LocalManualPlayGuard.IsActive}, pickFlow={IsCombatUiInPickFlow()}, "
                    + $"overlay={NOverlayStack.Instance?.ScreenCount ?? 0}, source={AllWakuuAutoEndSource}");
                return;
            }

            // 逐席**重新扫**（不用门里的 memo：隔了一帧，手牌/能量都可能变了）。
            DescribeAllWakuuTurn(combatState, null, out AllWakuuTurnFacts facts);
            bool scopeStillValid = facts.AllSeatsHosted || facts.AllHumanSeatsEnded;
            if (!scopeStillValid || !facts.NoPlayableCard || facts.PlayLoopInFlight || !facts.HasPendingSeat)
            {
                LocalMultiControlLogger.Info(
                    $"全瓦库局自动收口取消（状态已变）: round={combatState.RoundNumber}, {facts.Detail}, source={AllWakuuAutoEndSource}");
                return;
            }

            LocalMultiControlLogger.Info(
                $"全瓦库局托管已全部打完，自动收口: round={combatState.RoundNumber}, 观察窗={quietMs}ms, "
                + $"{facts.Detail}, source={AllWakuuAutoEndSource}");
            TryEndAllPlayersWhenNoCards(combatState, AllWakuuAutoEndSource);
        }
        catch (Exception exception)
        {
            // 收口失败绝不能冒穿到 Godot 的 deferred 回调（那会把异常打到引擎层、连带吞掉回合推进）。
            LocalMultiControlLogger.Warn($"全瓦库局自动收口失败（已忽略）: {exception.Message}");
        }
    }

    /// <summary>一次「全瓦库局面」的逐席事实（r370）。只在本文件内用，字段名就按判据命名。</summary>
    private readonly record struct AllWakuuTurnFacts(
        bool AllSeatsHosted,
        bool AllHumanSeatsEnded,
        bool NoPlayableCard,
        bool HasPendingSeat,
        bool PlayLoopInFlight,
        string Detail);

    /// <summary>
    /// 逐席收集「全瓦库自动收口」需要的事实（r370）。
    ///
    /// **只统计本段回合的行动参与者**（`TurnParticipationPolicy.CanDriveSeat`）：额外回合里非参与者
    /// 这一回合本来就不能行动，把它的手牌算进"还有牌可打"只会让收口永远不触发；
    /// 而 `TryEndAllPlayersWhenNoCards` 本身也只结束参与者，两边口径必须一致。
    ///
    /// <paramref name="hasPlayableCards"/> 传 null = 现场按托管口径扫（`HasHostedPlayableCards`）；
    /// 传函数 = 复用本 tick 门里已经算好的结论（12 席整桌重扫一次实测 111ms）。
    /// </summary>
    private static void DescribeAllWakuuTurn(
        CombatState combatState,
        Func<Player, bool>? hasPlayableCards,
        out AllWakuuTurnFacts facts)
    {
        bool allSeatsHosted = true;
        bool allHumanSeatsEnded = true;
        bool noPlayableCard = true;
        bool hasPendingSeat = false;
        bool playLoopInFlight = false;
        List<ulong> seats = new();
        List<string> blockers = new();

        foreach (Player player in combatState.Players)
        {
            if (player?.Creature == null || !player.Creature.IsAlive)
            {
                continue;
            }

            if (!TurnParticipationPolicy.CanDriveSeat(
                    currentSideIsPlayer: true,
                    isPartOfPlayerTurn: CombatManager.Instance.IsPartOfPlayerTurn(player)))
            {
                continue;
            }

            seats.Add(player.NetId);

            // ① 不是托管席位（真人 / 第三方 Bot / 遗物被摘掉的瓦库）⇒ 全瓦库口径不成立；
            //    但 2026-11-28 起允许另一种收口范围：**这些席位全部已经结束回合**之后，
            //    剩下的托管席位也该自动收口（用户口径，见 AllWakuuAutoEndPolicy）。
            if (!LocalWakuuRelicRuntime.IsAutoplayHosted(player))
            {
                allSeatsHosted = false;
                bool ready = CombatManager.Instance.IsPlayerReadyToEndTurn(player);
                if (!ready)
                {
                    allHumanSeatsEnded = false;
                }

                blockers.Add($"{player.NetId}:not-hosted{(ready ? "(ready)" : string.Empty)}");
                continue;
            }

            // ② 有出牌循环在飞 ⇒ 它正打着，等它自己收手。
            if (LocalWakuuRelicRuntime.HasPlayLoopInFlight(player.NetId, PlayLoopInFlightTrustMs))
            {
                playLoopInFlight = true;
                noPlayableCard = false;
                blockers.Add($"{player.NetId}:in-flight");
                continue;
            }

            // ③ 托管口径下还有能打的牌（**不许绕开** `HasHostedPlayableCards`）。
            bool playable = hasPlayableCards != null
                ? hasPlayableCards(player)
                : LocalWakuuRelicRuntime.HasHostedPlayableCards(player, combatState.RoundNumber);
            if (playable)
            {
                noPlayableCard = false;
                blockers.Add($"{player.NetId}:has-playable");
                continue;
            }

            // ④ 还没 ready ⇒ 这一席确实需要被收口。
            if (!CombatManager.Instance.IsPlayerReadyToEndTurn(player))
            {
                hasPendingSeat = true;
            }
        }

        facts = new AllWakuuTurnFacts(
            allSeatsHosted,
            allHumanSeatsEnded,
            noPlayableCard,
            hasPendingSeat,
            playLoopInFlight,
            $"席位=[{string.Join(",", seats)}], 阻止=[{string.Join(",", blockers)}]");
    }

    /// <summary>每种被挡原因**本战斗内只打一条**（避免"大多数局根本不是全瓦库"时每 2 秒刷一行）。</summary>
    private static void LogAllWakuuBlockedOnce(
        AllWakuuAutoEndBlockReason reason,
        CombatState combatState,
        AllWakuuTurnFacts facts)
    {
        if (!_allWakuuBlockLoggedReasons.Add(reason))
        {
            return;
        }

        LocalMultiControlLogger.Info(
            $"全瓦库局自动收口未触发: reason={reason}, round={combatState.RoundNumber}, {facts.Detail}, "
            + $"source={AllWakuuAutoEndSource}");
    }

    /// <summary>
    /// r415：延后收口早退原因**本战斗内每种只打一条**（同 <see cref="LogAllWakuuBlockedOnce"/> 的理由：
    /// 非全瓦库局这条路径会反复进观察窗，不去重会每 800ms 刷一行）。
    /// </summary>
    private static void LogAllWakuuExecuteSkippedOnce(string reason, CombatState combatState, string detail)
    {
        if (!_allWakuuExecuteSkipLoggedReasons.Add(reason))
        {
            return;
        }

        LocalMultiControlLogger.Info(
            $"全瓦库局自动收口早退: reason={reason}, round={combatState.RoundNumber}, {detail}, "
            + $"source={AllWakuuAutoEndSource}");
    }

    private static void ResetAllWakuuQuietWindow()
    {
        _allWakuuQuietSinceMs = 0L;
        _allWakuuLastEligibleMs = 0L;
        _allWakuuQuietRound = -1;
        _allWakuuQuietCombatIdentity = int.MinValue;
    }

    /// <summary>换战斗 / 退局复位：观察窗 + "已排延后"标记 + 被挡日志去重（含 r415 的延后早退去重）。</summary>
    private static void ResetAllWakuuAutoEndState()
    {
        ResetAllWakuuQuietWindow();
        _allWakuuAutoEndDeferred = false;
        _allWakuuBlockLoggedReasons.Clear();
        _allWakuuExecuteSkipLoggedReasons.Clear();
    }

    /// <summary>
    /// r358：记录"战神这一席的托管调度被挡"。连续被
    /// <see cref="TempSeatSchedulingStallPolicy.IsBlockingRejection"/> 认定的理由挡住超过
    /// <see cref="TempSeatSchedulingStallGraceMs"/> ⇒ **兜底替它结束回合**。
    ///
    /// 兜底的必要性：战神不计入 `LocalPlayerIds`，`TryEndAllPlayersWhenNoCards` 之外**没有任何别的地方**
    /// 会无条件替它 ready；而"手上有托管能打的牌"会让空闲收口一直不敢收它。没有这条兜底，
    /// 只要它调度不上（作用域泄漏 / 循环卡死），真人「结束回合」就会**永久卡住**（2026-11-15 实机）。
    /// </summary>
    private static void NoteTempSeatSchedulingRejected(Player warGod, CombatState combatState, string reason)
    {
        if (!TempSeatSchedulingStallPolicy.IsBlockingRejection(reason))
        {
            ClearTempSeatSchedulingStall(warGod.NetId);
            return;
        }

        // 2026-11-28（r410 实机定性）：**有人正在出牌时不许累计"卡住"**。
        // 被挡的原因里 `selector-scope-busy` / `watchdog-in-flight` 多半是"别的席位（或它自己）
        // 正在跑一段长出牌循环"——那是正常排队，不是卡死。旧口径 8 秒到点就替战神结束回合，
        // 它手上剩下的牌就再也打不出去了（用户报的「点结束回合把战神回合也结束了」）。
        // 真卡死（作用域泄漏/循环永不返回）由 `HasAnyPlayLoopInFlight` 的年龄过滤 + 调度侧超时兜住。
        if (LocalWakuuRelicRuntime.HasAnyPlayLoopInFlight(PlayLoopInFlightTrustMs))
        {
            ClearTempSeatSchedulingStall(warGod.NetId);
            NoteTempSeatStallDeferredOnce(warGod.NetId, combatState, reason);
            return;
        }

        long nowMs = (long)Time.GetTicksMsec();
        if (!_tempSeatBlockedSinceMs.TryGetValue(warGod.NetId, out long blockedSinceMs))
        {
            _tempSeatBlockedSinceMs[warGod.NetId] = nowMs;
            return;
        }

        if (!TempSeatSchedulingStallPolicy.ShouldForceEnd(blockedSinceMs, nowMs, TempSeatSchedulingStallGraceMs))
        {
            return;
        }

        _tempSeatBlockedSinceMs.Remove(warGod.NetId);
        if (CombatManager.Instance?.IsPlayerReadyToEndTurn(warGod) ?? true)
        {
            return;
        }

        int blockedMs = (int)Math.Min(int.MaxValue, nowMs - blockedSinceMs);
        LocalMultiControlLogger.Warn(
            "战神长时间调度不上（出牌作用域疑似卡死），兜底替它结束回合以免整桌推不动: "
            + $"seat={warGod.NetId}, reason={reason}, blockedMs={blockedMs}, round={combatState.RoundNumber}");
        // r288 的口径：结束回合会**同步**跑完 turn-end 前缀（实测单次可达 702ms），绝不能在逐帧门里直接做。
        Player targetWarGod = warGod;
        Callable.From(() => HellwarWarGodFactory.EndWarGodTurn(targetWarGod, "[地狱战神]", "war-god-stall-fallback"))
            .CallDeferred();
    }

    private static void ClearTempSeatSchedulingStall(ulong seatId)
    {
        if (_tempSeatBlockedSinceMs.Count > 0)
        {
            _tempSeatBlockedSinceMs.Remove(seatId);
        }
    }

    /// <summary>
    /// 2026-11-28：「有出牌循环在飞 ⇒ 本次被挡不累计卡死」的自证锚点（每个 `席位:回合` 只打一条）。
    ///
    /// 之所以必须留锚点（不只是静默跳过）：这条改动会把「真的没累计」与「累计了但没到 8 秒」
    /// 两种情况分开 —— 验收时按 `战神卡死计时已让开` 的条数对上"被挡但有人正在出牌"的次数即可。
    /// </summary>
    private static void NoteTempSeatStallDeferredOnce(ulong seatId, CombatState combatState, string reason)
    {
        string key = $"{combatState.RoundNumber}:{seatId}";
        if (!_tempSeatStallDeferredLogged.Add(key))
        {
            return;
        }

        LocalMultiControlLogger.Info(
            "战神卡死计时已让开（有出牌循环正在跑，属正常排队，不替它结束回合）: "
            + $"seat={seatId}, reason={reason}, round={combatState.RoundNumber}");
    }

    /// <summary>
    /// r326：从「本 tick 门里」的结果里取该席位"托管还有没有牌可打"，供点击路径复用（避免整桌重扫）。
    /// 只在**同一回合 + ≤<see cref="TickPlayableMemoFreshMs"/>** 内有效；否则返回 false 让调用方现场扫。
    /// </summary>
    private static bool TryGetPlayableFromTickMemo(Player player, CombatState combatState, out bool playable)
    {
        playable = false;
        if (_tickPlayableMemoRound != combatState.RoundNumber)
        {
            return false;
        }

        long nowMs = (long)Time.GetTicksMsec();
        if (nowMs - _tickPlayableMemoAtMs > TickPlayableMemoFreshMs)
        {
            return false;
        }

        return _tickPlayableMemo.TryGetValue(player.NetId, out playable);
    }

    public static bool TryManualEndTurnAutoCloseAllPlayers()
    {
        if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress)
        {
            return false;
        }

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        if (combatUi == null)
        {
            return false;
        }

        NPlayerHand hand = combatUi.Hand;
        if (hand.InCardPlay || hand.IsInCardSelection || (NTargetManager.Instance?.IsInSelection ?? false))
        {
            return false;
        }

        CombatState? combatState = TryGetCombatState(combatUi);
        if (combatState == null || combatState.CurrentSide != CombatSide.Player)
        {
            return false;
        }

        if (RunManager.Instance.ActionQueueSynchronizer.CombatState != ActionSynchronizerCombatState.PlayPhase)
        {
            return false;
        }

        RefreshAutoEndTrackingForCombat(combatState);

        foreach (Player player in combatState.Players)
        {
            // 只管我们驱动的席位（本机会话 + 战神）：第三方 Bot 手上有没有牌，不该拦住我们收口自己的席位。
            // r358：战神必须算进来 —— 漏了它就会出现"门里看不到它的牌 ⇒ 误判全员无牌 ⇒ 收口后分母仍差一个"。
            if (!IsLocalDrivenSeat(player) || player.Creature == null || !player.Creature.IsAlive)
            {
                continue;
            }

            // r283：额外回合里"非参与者"这一回合本来就不能行动 —— 它手上有没有牌都不该挡住
            // 参与者这边的全员结束（否则别人的额外回合会被它拖住）。
            if (!TurnParticipationPolicy.CanDriveSeat(
                    currentSideIsPlayer: true,
                    isPartOfPlayerTurn: CombatManager.Instance.IsPartOfPlayerTurn(player)))
            {
                continue;
            }

            // r263：**托管口径**（见 HasHostedPlayableCards）—— 只剩"托管打不了"的牌时必须放行，
            // 否则真人点「结束回合」会被永远挡住（r262 实机现象，日志 16 条"检测到仍有可出牌角色"）。
            // 真人真想手动打那张牌，直接打即可（这条只看"要不要触发全员结束"）。
            // r326：优先复用**本 tick 门里**算好的结论（12 席整桌重扫一次实测 111ms = 点击卡顿的来源），
            // 只有该席位这一 tick 没被算过（极少）才现场扫一张。
            bool hasPlayableCards = TryGetPlayableFromTickMemo(player, combatState, out bool memoPlayable)
                ? memoPlayable
                : LocalWakuuRelicRuntime.HasHostedPlayableCards(player, combatState.RoundNumber);
            if (hasPlayableCards)
            {
                // r358：带上席位与"是不是临时席位"—— 当日实机这条日志一条都没有，正是因为战神被前一行跳过。
                LocalMultiControlLogger.Info(
                    "玩家主动结束回合时检测到仍有可出牌角色，不触发全员结束: "
                    + $"round={combatState.RoundNumber}, player={player.NetId}, tempSeat={LocalSelfCoopContext.IsTemporarySeat(player.NetId)}, source=manual-end-turn");
                return false;
            }
        }

        return TryEndAllPlayersWhenNoCards(combatState, "manual-end-turn");
    }

    /// <summary>
    /// 战斗内「强行结束回合」按钮（r364）：让**托管席位**（战神 / 瓦库形态）本回合停手，
    /// 并直接结束它们的回合 —— 解决"切不到战神视角，只能等它打到上限（cap=60）"。
    ///
    /// 只结束托管席位，不碰真人席位（真人可能想自己打最后一张）；
    /// 结束按**外部结束**记账（不包 `BeginModIssuedEnd`）⇒ 托管出牌循环在下一张牌之前就熔断停手
    /// （见 <see cref="WakuuTurnEndOrigin.ShouldStopAutoplay"/>），这才是"强行"的语义。
    /// </summary>
    public static void RequestForceEndHostedTurns(string source)
    {
        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        CombatState? combatState = combatUi != null ? TryGetCombatState(combatUi) : null;

        // 判据顺序与 `TryManualEndTurnAutoCloseAllPlayers` 一致：先环境、再出牌/选牌在飞、最后数席位。
        bool selectionBusy = IsCombatUiInPickFlow()
            || (NOverlayStack.Instance?.ScreenCount ?? 0) > 0;
        int endableSeats = combatState != null ? CountEndableHostedSeats(combatState) : 0;

        ForceEndTurnBlockReason gate = ForceEndTurnPolicy.EvaluateGate(
            LocalSelfCoopContext.IsEnabled,
            RunManager.Instance.IsInProgress,
            combatInProgress: combatState != null && CombatManager.Instance.IsInProgress,
            sideIsPlayer: combatState?.CurrentSide == CombatSide.Player,
            playPhase: RunManager.Instance.ActionQueueSynchronizer.CombatState == ActionSynchronizerCombatState.PlayPhase,
            selectionBusy,
            endableSeats);

        if (!ForceEndTurnPolicy.IsAllowed(gate))
        {
            LocalMultiControlLogger.Info(
                $"强行结束托管回合被拒: reason={gate}, round={combatState?.RoundNumber ?? -1}, "
                + $"可结束席位={endableSeats}, source={source}");

            if (gate == ForceEndTurnBlockReason.SelectionBusy)
            {
                NGame.Instance?.AddChildSafely(NFullscreenTextVfx.Create(LocalModText.ForceEndHostedSelectionBusy));
            }
            else if (gate == ForceEndTurnBlockReason.NothingToForce)
            {
                NGame.Instance?.AddChildSafely(NFullscreenTextVfx.Create(LocalModText.ForceEndHostedNothingToForce));
            }

            return;
        }

        // 战斗身份复位：记账键带战斗身份，跨战斗的回合号撞车是 r325 的坑。
        RefreshAutoEndTrackingForCombat(combatState!);

        LocalMultiControlLogger.Info(
            $"强行结束托管回合（按钮）: round={combatState!.RoundNumber}, 可结束席位={endableSeats}, "
            + $"战斗内席位={combatState.Players.Count}, source={source}");

        // `PlayerCmd.EndTurn` 会**同步**跑完整个 turn-end 前缀（实测单次可达 702ms，见
        // `HellwarWarGodFactory.TryEndIdleWarGodTurns` 的注释）⇒ 不在按钮信号里直接做，延后一帧、
        // 到执行时再逐席复核（与 `TryEndAllPlayersWhenNoCards` 的口径一致）。
        Callable.From(() => ExecuteForceEndHostedTurns(combatState, source)).CallDeferred();
    }

    /// <summary>
    /// 按钮要不要显示：有"还没 ready 的托管席位"就显示（出牌/选牌在飞时也显示，点了会得到明确提示，
    /// 比按钮忽然消失更好定位）。
    /// </summary>
    public static bool ShouldShowForceEndButton()
    {
        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        CombatState? combatState = combatUi != null ? TryGetCombatState(combatUi) : null;
        int endableSeats = combatState != null ? CountEndableHostedSeats(combatState) : 0;

        return ForceEndTurnPolicy.ShouldShowButton(
            LocalSelfCoopContext.IsEnabled,
            RunManager.Instance.IsInProgress,
            combatInProgress: combatState != null && CombatManager.Instance.IsInProgress,
            sideIsPlayer: combatState?.CurrentSide == CombatSide.Player,
            playPhase: RunManager.Instance.ActionQueueSynchronizer.CombatState == ActionSynchronizerCombatState.PlayPhase,
            endableSeats);
    }

    private static int CountEndableHostedSeats(CombatState combatState)
    {
        int count = 0;
        foreach (Player player in combatState.Players)
        {
            if (TryDescribeForceEndCandidate(player, out _))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// 这一席是不是本次强行结束的目标；不是则给出原因（只用于日志/跳过清单）。
    /// </summary>
    private static bool TryDescribeForceEndCandidate(Player? player, out string reason)
    {
        reason = string.Empty;
        if (player == null)
        {
            reason = "null";
            return false;
        }

        // 只管我们驱动的席位：本机会话 + 临时席位（战神）。第三方 Bot 的回合该由它自己的 mod 结束。
        if (!IsLocalDrivenSeat(player))
        {
            reason = "not-local-driven";
            return false;
        }

        bool participates = TurnParticipationPolicy.CanDriveSeat(
            currentSideIsPlayer: true,
            isPartOfPlayerTurn: CombatManager.Instance.IsPartOfPlayerTurn(player));
        bool ready = CombatManager.Instance.IsPlayerReadyToEndTurn(player);
        bool hosted = LocalWakuuRelicRuntime.IsAutoplayHosted(player);
        bool hasCreature = player.Creature != null;
        bool alive = player.Creature?.IsAlive ?? false;

        if (ForceEndTurnPolicy.ShouldEndSeat(hosted, hasCreature, alive, participates, ready))
        {
            return true;
        }

        reason = !hosted ? "not-hosted"
            : !hasCreature ? "no-creature"
            : !alive ? "dead"
            : !participates ? "not-part-of-this-turn"
            : "already-ready";
        return false;
    }

    private static void ExecuteForceEndHostedTurns(CombatState combatState, string source)
    {
        if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress)
        {
            return;
        }

        if (combatState.CurrentSide != CombatSide.Player
            || RunManager.Instance.ActionQueueSynchronizer.CombatState != ActionSynchronizerCombatState.PlayPhase)
        {
            LocalMultiControlLogger.Info(
                $"强行结束托管回合未执行（执行时环境已变）: round={combatState.RoundNumber}, "
                + $"side={combatState.CurrentSide}, sync={RunManager.Instance.ActionQueueSynchronizer.CombatState}, source={source}");
            return;
        }

        List<ulong> endedSeats = new();
        List<string> skippedSeats = new();
        foreach (Player player in combatState.Players)
        {
            if (player == null)
            {
                continue;
            }

            if (!TryDescribeForceEndCandidate(player, out string reason))
            {
                // 只记录"我们驱动但没被结束"的席位，第三方 Bot / 真人席位不刷屏。
                if (IsLocalDrivenSeat(player))
                {
                    skippedSeats.Add($"{player.NetId}:{reason}");
                }

                continue;
            }

            // 与 `TryEndAllPlayersWhenNoCards` 同一套台账（同键）—— 避免"强行结束 + 随后收口"对同一席重复发结束动作。
            string key = $"{_lastAutoEndCombatIdentity}:{combatState.RoundNumber}:{player.NetId}";
            if (!_wakuuAutoEndIssued.Add(key))
            {
                skippedSeats.Add($"{player.NetId}:already-issued");
                continue;
            }

            try
            {
                // ⚠ 刻意**不**包 `WakuuTurnEndOrigin.BeginModIssuedEnd`：强行结束 = 外部结束 ⇒
                // 托管链下一张牌之前就熔断（`ShouldStopAutoplay` 的 `endedExternally` 分支）。
                // 包成"模组收口"反而会被放行继续打（BUG-10 的口径），那就不是"强行"了。
                PlayerCmd.EndTurn(player, canBackOut: false);
                endedSeats.Add(player.NetId);
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn(
                    $"强行结束托管回合失败（已跳过该席位）: seat={player.NetId}, couldBeTempSeat="
                    + $"{LocalSelfCoopContext.IsTemporarySeat(player.NetId)}, error={exception.Message}");
            }
        }

        LocalMultiControlLogger.Info(
            $"强行结束托管回合已发出: round={combatState.RoundNumber}, 已结束=[{string.Join(",", endedSeats)}], "
            + $"未结束=[{string.Join(",", skippedSeats)}], 战斗内席位={combatState.Players.Count}, source={source}");
    }

    private static bool TryEndAllPlayersWhenNoCards(CombatState combatState, string source)
    {
        if (_allPlayersAutoEndedRounds.Contains(combatState.RoundNumber))
        {
            return false;
        }

        bool endedAnyPlayer = false;
        // r358：点名"这次到底结束了谁"—— 当日实机只结束了 2 个真人席位、战神被跳过，日志里却看不出来。
        List<ulong> endedSeats = new();
        foreach (Player player in combatState.Players)
        {
            // 只结束我们驱动的席位（本机会话 + 战神）：第三方 Bot 的回合该由它自己的 mod 结束，
            // 我们替它 `EndTurn` 会污染它的动作流（r144 实机：日志里出现过对 Bot 席位的切人失败告警）。
            // r358：战神是**我们**的临时席位，且计入结束回合的分母 —— 不收它，分母就永远差一个（当日实机死锁）。
            if (!IsLocalDrivenSeat(player) || player.Creature == null || !player.Creature.IsAlive)
            {
                continue;
            }

            // r283：额外回合里只有参与者可以"结束回合"（对非参与者发结束动作会搅乱回合链）。
            if (!TurnParticipationPolicy.CanDriveSeat(
                    currentSideIsPlayer: true,
                    isPartOfPlayerTurn: CombatManager.Instance.IsPartOfPlayerTurn(player)))
            {
                continue;
            }

            // r358：临时席位（战神）**托管还有能打的牌时不要替它收口** —— Phase 3 的设计是"托管先打、
            // 打光才 ready"。这里刻意再判一次（点击路径已在门里判过；自动兜底路径没判），
            // 否则"切换不到下一个可操作席位"的兜底会顺手把战神的回合收掉。
            // 它若因为调度卡死而永远 ready 不了，由 `NoteTempSeatSchedulingRejected` 的兜底收口接住。
            if (LocalSelfCoopContext.IsTemporarySeat(player.NetId))
            {
                bool tempSeatPlayable = TryGetPlayableFromTickMemo(player, combatState, out bool tempSeatMemo)
                    ? tempSeatMemo
                    : LocalWakuuRelicRuntime.HasHostedPlayableCards(player, combatState.RoundNumber);
                if (tempSeatPlayable)
                {
                    continue;
                }
            }

            if (CombatManager.Instance.IsPlayerReadyToEndTurn(player))
            {
                continue;
            }

            string key = $"{_lastAutoEndCombatIdentity}:{combatState.RoundNumber}:{player.NetId}";
            if (!_wakuuAutoEndIssued.Add(key))
            {
                continue;
            }

            // 标记"这一次结束是模组自己发起的"：`WakuuTurnEndOrigin` 借此把「模组收口」与
            // 「卡牌效果强行结束」（如虚空形态）区分开 —— 前者允许本回合内拿到新牌继续打，
            // 后者必须停手（BUG-10）。见 WakuuTurnEndOrigin 的注释。
            WakuuTurnEndOrigin.BeginModIssuedEnd();
            try
            {
                MegaCrit.Sts2.Core.Commands.PlayerCmd.EndTurn(player, canBackOut: false);
            }
            finally
            {
                WakuuTurnEndOrigin.EndModIssuedEnd();
            }

            endedAnyPlayer = true;
            endedSeats.Add(player.NetId);
        }

        if (endedAnyPlayer)
        {
            _allPlayersAutoEndedRounds.Add(combatState.RoundNumber);
            LocalMultiControlLogger.Info(
                "检测到全员无牌可出，已自动结束全部角色回合: "
                + $"round={combatState.RoundNumber}, source={source}, "
                + $"已结束=[{string.Join(",", endedSeats)}], 战斗内席位={combatState.Players.Count}");
        }

        return endedAnyPlayer;
    }

    /// <summary>
    /// 回合开始时的"战斗级状态复位"入口（r285）。**已有的复位枢纽**是
    /// <see cref="RefreshAutoEndTrackingForCombat"/>（战斗身份变了就清台账 + 归因表 + 各项节流），
    /// 但它原先只在**看门狗那条 100ms 重活**里跑 —— 而新一场战斗的第一个 `SetupPlayerTurn`
    /// 往往比我们下一次 tick **更早**。后果（2026-10-19 r284 日志实测）：
    /// <code>13049 [回合归属] 同一回合里开了新一段回合（**额外回合**）… player=…326, round=1
    /// 13059 …327, round=1
    /// 13358 检测到战斗场次切换，重置瓦库自动结束回合状态: combat=32704528   ← 复位比上面那两条晚</code>
    /// ① 上一条"额外回合"锚点是**误报**（其实是上一场战斗 round 1 的残留记录被清掉）；
    /// ② 更要紧的是 `_allPlayersAutoEndedRounds` / `_wakuuAutoEndIssued` 这类按回合号记的台账
    ///   也会**跨战斗**命中同一回合号 ⇒ 新战斗第一回合可能出现"全员无牌却不自动收口"。
    /// 所以把复位提前到"玩家回合开始"这个最早的既有挂点上（与 <c>SetupPlayerTurn</c> 前缀共用）。
    /// </summary>
    public static void RefreshCombatScopedStateAtTurnStart(CombatState combatState, string source)
    {
        try
        {
            RefreshAutoEndTrackingForCombat(combatState, source);
        }
        catch (Exception exception)
        {
            // 纯台账复位，绝不能打断 SetupPlayerTurn。
            LocalMultiControlLogger.Warn($"回合开始的战斗级状态复位失败（已忽略）: {exception.Message}");
        }
    }

    private static void RefreshAutoEndTrackingForCombat(CombatState combatState, string source = "combat-tick")
    {
        int combatIdentity = RuntimeHelpers.GetHashCode(combatState);
        if (_lastAutoEndCombatIdentity == combatIdentity)
        {
            return;
        }

        _lastAutoEndCombatIdentity = combatIdentity;
        _wakuuAutoEndIssued.Clear();
        _allPlayersAutoEndedRounds.Clear();
        // 回合号只在战斗内有意义 → 换战斗时清空"每回合一次"的名额与待处理请求，以及"谁结束了这一位"的归因表。
        WakuuRoundSwitchLedger.Reset();
        WakuuTurnEndOrigin.ResetForCombat();
        _pendingManualEndTurnPlayerId = null;
        _pendingManualEndTurnRound = -1;
        _lastEndTurnReconcileAttemptMs = 0L;
        _endTurnReconcileLogCount = 0;
        // r288：手牌可出牌结果的跨 tick 复用缓存是**按战斗**的（RoundNumber 会重置），换战斗必须清。
        _hostedPlayableCache.Clear();
        // r326：点击路径复用的"本 tick 结论"同样按战斗/回合失效。
        _tickPlayableMemo.Clear();
        _tickPlayableMemoAtMs = 0L;
        _tickPlayableMemoRound = -1;
        // r358：战神"调度被挡"的计时同样按战斗失效（上一场卡住的席位不该让新战斗的同一席位被立刻兜底收口）。
        _tempSeatBlockedSinceMs.Clear();
        // r370：全瓦库自动收口的观察窗/日志去重同样按战斗失效（回合号会重置，旧窗口属于上一场）。
        ResetAllWakuuAutoEndState();
        LocalMultiControlLogger.Info(
            $"检测到战斗场次切换，重置瓦库自动结束回合状态: combat={combatIdentity}, source={source}");
        // r358：上一场战斗结束时还卡在 await 上的出牌循环**永远不会返回** ⇒ 它们的租约只增不减，
        // 会让**新战斗**里非并发档席位（战神）每次调度都被 `selector-scope-busy` 挡回（2026-11-15 实机根因）。
        // 换战斗 = 这些任务一定不会返回，直接清账；清完探针才有机会自愈选择器栈残留。
        LocalWakuuRelicRuntime.ResetSelectorScopeLeases($"combat-switch-{combatIdentity}");
        LocalWakuuRelicRuntime.ProbeAndRecoverSelectorStack($"combat-switch-{combatIdentity}", allowRecover: true);
    }

    public static void RecordManualEndTurnIntent(ulong playerId, string source)
    {
        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        CombatState? combatState = combatUi != null ? TryGetCombatState(combatUi) : null;
        _pendingManualEndTurnPlayerId = playerId;
        _pendingManualEndTurnRound = combatState?.RoundNumber ?? -1;
        LocalMultiControlLogger.Info($"已记录手动结束回合意图: player={playerId}, round={_pendingManualEndTurnRound}, source={source}");
    }

    /// <summary>
    /// 为瓦库名单内的玩家发放托管遗物（已持有则跳过，可重复调用）。
    /// r83 起同时作为"遗物被第三方效果移除后的补发入口"。
    /// </summary>
    public static async Task GrantWakuuRelicsAsync(RunState runState)
    {
        if (!LocalSelfCoopContext.IsEnabled)
        {
            return;
        }

        List<ulong> wakuuPlayerIds = LocalSelfCoopContext.GetWakuuPlayerIdsSnapshot();
        if (wakuuPlayerIds.Count == 0)
        {
            return;
        }

        foreach (ulong playerId in wakuuPlayerIds)
        {
            Player? player = runState.GetPlayer(playerId);
            if (player == null)
            {
                continue;
            }

            bool useForm = LocalWakuuAutopilotConfig.UseVakuuForm;
            RelicModel? existing = useForm
                ? (RelicModel?)LocalWakuuRelicRuntime.TryGetWakuuFormRelic(player)
                : LocalWakuuRelicRuntime.TryGetWakuuRelic(player);
            if (existing != null)
            {
                continue;
            }

            // 跨开关切换旧存档时可能两件遗物并存（+1 能量叠加），打日志说明即可，不做自动拆除。
            RelicModel? other = useForm
                ? (RelicModel?)LocalWakuuRelicRuntime.TryGetWakuuRelic(player)
                : (RelicModel?)LocalWakuuRelicRuntime.TryGetWakuuFormRelic(player);
            if (other != null)
            {
                LocalMultiControlLogger.Warn(
                    $"检测到玩家同时持有两种瓦库遗物（跨开关切换存档导致），能量将叠加: player={playerId}, "
                    + $"mode={(useForm ? "瓦库形态" : "永久低语耳环")}");
            }

            RelicModel granted = useForm
                ? ModelDb.Relic<LocalWakuuFormRelic>().ToMutable()
                : ModelDb.Relic<LocalWakuuStarterRelic>().ToMutable();
            granted.FloorAddedToDeck = Math.Max(1, runState.TotalFloor);
            player.AddRelicInternal(granted);
            SaveManager.Instance.MarkRelicAsSeen(granted);
            await granted.AfterObtained();
            LocalMultiControlLogger.Info(
                $"已为瓦库角色自动发放托管遗物: player={playerId}, relic={granted.Id.Entry}, mode={(useForm ? "瓦库形态" : "永久低语耳环")}");
        }
    }

    /// <summary>
    /// ④「瓦库的爹」：给**真人席位**（= 本地多控会话内、未被瓦库接管的席位）发放遗物【瓦库的爹】
    /// （已持有则跳过，可重复调用 —— 与 <see cref="GrantWakuuRelicsAsync"/> 同一套写法）。
    ///
    /// 门禁 = 配置开关 <see cref="LocalWakuuAutopilotConfig.VakuuDaddy"/>（**默认关**）+ 本地多控会话；
    /// 逐席位判据收在纯逻辑 <see cref="WakuuDaddyPolicy.ShouldGrantRelic"/>（有单测）。
    /// 遗物的效果（战斗开始时给 3 张占位牌）在 <see cref="LocalWakuuDaddyRelic"/> 里。
    /// </summary>
    public static async Task GrantWakuuDaddyRelicAsync(RunState runState)
    {
        if (!LocalSelfCoopContext.IsEnabled)
        {
            return;
        }

        bool featureEnabled = LocalWakuuAutopilotConfig.VakuuDaddy;
        foreach (ulong playerId in LocalSelfCoopContext.LocalPlayerIds)
        {
            bool shouldGrant = WakuuDaddyPolicy.ShouldGrantRelic(
                featureEnabled,
                LocalSelfCoopContext.IsLocalSessionSeat(playerId),
                LocalSelfCoopContext.IsWakuuEnabled(playerId));
            if (!shouldGrant)
            {
                continue;
            }

            Player? player = runState.GetPlayer(playerId);
            if (player == null || player.Relics.Any(relic => relic is LocalWakuuDaddyRelic))
            {
                continue;
            }

            RelicModel granted = ModelDb.Relic<LocalWakuuDaddyRelic>().ToMutable();
            granted.FloorAddedToDeck = Math.Max(1, runState.TotalFloor);
            player.AddRelicInternal(granted);
            SaveManager.Instance.MarkRelicAsSeen(granted);
            await granted.AfterObtained();
            LocalMultiControlLogger.Info(
                $"已为真人角色发放【瓦库的爹】遗物（战斗开始给 3 张占位牌）: player={playerId}, relic={granted.Id.Entry}");
        }
    }

    /// <summary>
    /// 战灵召唤（原 ④「地狱战神」，#21）Phase 1：给**真人席位**发放遗物【地狱耳环】
    /// （已持有则跳过，可重复调用 —— 与 <see cref="GrantWakuuDaddyRelicAsync"/> 同一套写法）。
    ///
    /// 门禁 = 配置开关 <see cref="LocalWakuuAutopilotConfig.HellwarGod"/>（**默认关**）+ 本地多控会话；
    /// 逐席位判据收在纯逻辑 <see cref="HellwarSummonPolicy.ShouldGrantEarring"/>（有单测）。
    /// 计数来源（休息处【分裂精神】）见 <see cref="HellwarSplitSpiritOption"/>。
    /// </summary>
    public static async Task GrantHellwarEarringAsync(RunState runState)
    {
        if (!LocalSelfCoopContext.IsEnabled)
        {
            return;
        }

        bool featureEnabled = LocalWakuuAutopilotConfig.HellwarGod;
        foreach (ulong playerId in LocalSelfCoopContext.LocalPlayerIds)
        {
            bool shouldGrant = HellwarSummonPolicy.ShouldGrantEarring(
                featureEnabled,
                LocalSelfCoopContext.IsLocalSessionSeat(playerId),
                LocalSelfCoopContext.IsWakuuEnabled(playerId));
            if (!shouldGrant)
            {
                continue;
            }

            Player? player = runState.GetPlayer(playerId);
            if (player == null || player.Relics.Any(relic => relic is LocalWakuuHellwarEarring))
            {
                continue;
            }

            RelicModel granted = ModelDb.Relic<LocalWakuuHellwarEarring>().ToMutable();
            granted.FloorAddedToDeck = Math.Max(1, runState.TotalFloor);
            player.AddRelicInternal(granted);
            SaveManager.Instance.MarkRelicAsSeen(granted);
            await granted.AfterObtained();
            LocalMultiControlLogger.Info(
                $"[地狱战神] 已为真人角色发放【地狱耳环】遗物（计数初始 {HellwarSummonPolicy.InitialSpiritCount}）: "
                + $"player={playerId}, relic={granted.Id.Entry}");

            // 「每幕自动获得计数」：进局这一刻可能已经进入第 1 幕（`EnterAct(0)` 与发放异步竞速），
            // 所以在发放点也补一次 —— 幂等靠遗物的 `LastRewardedActIndex` 水位（谁先到谁发，只发一次）。
            if (granted is LocalWakuuHellwarEarring earring)
            {
                earring.TryGrantActCharges(runState, "run-launched");
            }
        }
    }

    /// <summary>
    /// 「四权之神」（2026-12-04）：给**真人席位**发放遗物【四权之神】（已持有则跳过，可重复调用）。
    ///
    /// 门禁 = 配置开关 <see cref="LocalWakuuAutopilotConfig.FourElements"/>（**默认关**）+ 本地多控会话；
    /// 只发真人席位（瓦库席位不发 —— 它们由托管接管，死亡触发会给"自己"多算一份）。
    /// 计数（死亡触发次数）载体就是遗物本身（`[SavedProperty]`）；休息处【逆光】（原【四权裂生】）可 +1。
    /// </summary>
    public static async Task GrantFourElementsRelicAsync(RunState runState)
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalWakuuAutopilotConfig.FourElements)
        {
            return;
        }

        foreach (ulong playerId in LocalSelfCoopContext.LocalPlayerIds)
        {
            if (!LocalSelfCoopContext.IsLocalSessionSeat(playerId)
                || LocalSelfCoopContext.IsWakuuEnabled(playerId))
            {
                continue;
            }

            Player? player = runState.GetPlayer(playerId);
            if (player == null)
            {
                continue;
            }

            LocalWakuuFourElementsRelic? existing =
                player.Relics.OfType<LocalWakuuFourElementsRelic>().FirstOrDefault();
            if (existing != null)
            {
                // 2026-12-17：旧存档/读档里已满档但缺【总统令】时顺带补齐（幂等；没满档直接返回）。
                await FourElementsDecree.EnsureGrantedAsync(player, existing, "[四权之神]");
                continue;
            }

            RelicModel granted = ModelDb.Relic<LocalWakuuFourElementsRelic>().ToMutable();
            granted.FloorAddedToDeck = Math.Max(1, runState.TotalFloor);
            player.AddRelicInternal(granted);
            SaveManager.Instance.MarkRelicAsSeen(granted);
            await granted.AfterObtained();
            LocalMultiControlLogger.Info(
                $"[四权之神] 已为真人角色发放【四权之神】遗物（死亡触发次数 {FourElementsPolicy.InitialCharges}，"
                + $"上限 {FourElementsPolicy.MaxCharges}）: player={playerId}, relic={granted.Id.Entry}");
        }
    }

    /// <summary>
    /// 把归属切到会话受控位并刷新呈现（编排：写上下文 + 战斗界面 / 顶栏 / 牌组 / 房间刷新 + 回滚判定）。
    /// R4 收尾刀后，**判定与写入**在 <see cref="ControlContextAlignment"/>（该单元也会反过来调它触发刷新链）。
    /// </summary>
    internal static void ApplyControlContext(string source)
    {
        ulong? currentControlledPlayerId = Session.CurrentControlledPlayerId;
        if (!currentControlledPlayerId.HasValue)
        {
            return;
        }

        LocalWakuuRelicRuntime.ProbeAndRecoverSelectorStack($"apply-control-before-{source}", allowRecover: true);

        if (CombatManager.Instance.IsInProgress)
        {
            NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
            CombatState? combatState = combatUi != null ? TryGetCombatState(combatUi) : null;
            if (combatState != null && combatState.GetPlayer(currentControlledPlayerId.Value) == null)
            {
                LocalMultiControlLogger.Warn($"检测到无效战斗角色ID，回退到1号位: {currentControlledPlayerId.Value}");
                ulong fallbackPlayerId = Session.OrderedPlayerIds.FirstOrDefault();
                if (fallbackPlayerId != 0 && Session.TrySetCurrentPlayer(fallbackPlayerId))
                {
                    currentControlledPlayerId = Session.CurrentControlledPlayerId;
                }

                if (!currentControlledPlayerId.HasValue || combatState.GetPlayer(currentControlledPlayerId.Value) == null)
                {
                    return;
                }
            }
        }

        ulong? previousNetId = LocalContext.NetId;
        // R4 收尾刀：上下文三处写入（回环上下文 / 回环发送者 / Run 级同步器）收进唯一写入原语（行为逐字不变）。
        ControlContextAlignment.WriteSeatContext(currentControlledPlayerId.Value);

        bool combatUiRefreshSucceeded = RefreshCombatUiForControlledPlayer(currentControlledPlayerId.Value);
        if (CombatManager.Instance.IsInProgress && !combatUiRefreshSucceeded)
        {
            // 进行中的出牌/选牌流程只是瞬时占用，战斗UI稍后可安全重建。此时不再回滚上下文，
            // 保持已切换的 LocalContext/NetId，并延后到流程结束后补刷战斗UI与回合结束按钮状态，
            // 否则切人后回合结束按钮会消失/回滚且选牌弹窗展示错误角色的手牌。
            if (IsCombatUiInPickFlow())
            {
                ScheduleDeferredCombatUiRefresh(currentControlledPlayerId.Value);
            }
            else
            {
                // 非瞬时失败：若 LocalContext 已切换但战斗UI刷新失败，会导致“逻辑 owner 与显示 owner”分离，
                // 该状态会把后续出牌入队到错误玩家队列，因此这里必须立即回滚上下文。
                LocalMultiControlLogger.Warn($"控制上下文切换回滚：战斗UI刷新失败，target={currentControlledPlayerId.Value}");
                LocalContext.NetId = previousNetId;
                if (previousNetId.HasValue)
                {
                    ControlContextAlignment.WriteSeatContext(previousNetId.Value);
                }

                return;
            }
        }

        RefreshTopBarForControlledPlayer(currentControlledPlayerId.Value);
        RefreshDeckViewForControlledPlayer(currentControlledPlayerId.Value);
        RefreshRestSiteForControlledPlayer(currentControlledPlayerId.Value);
        // 切人前先收掉其他角色遗留的"已完成占卜"水晶球弹层，避免挡住当前角色的事件界面；
        // 同时吃掉待触发的事件自动切换标记，防止与本次手动/流程切换来回跳。
        CrystalSphereMirrorRuntime.CloseFinishedMinigameOverlays($"apply-control-{source}", consumePendingSwitch: true);
        RefreshEventRoomForControlledPlayer(currentControlledPlayerId.Value);
        LocalMerchantInventoryRuntime.RefreshShopRoomForPlayer(currentControlledPlayerId.Value);
        EnsureTreasureCursorVisibleAfterSwitch(source);
        // BUG-41：实例型 power（无厌沙虫的沙坑等，每个玩家一份实例）的图标可见性
        // 只在 NPowerContainer.SetCreature 时判一次 ⇒ 切前台后整块重建一次，
        // 否则 boss 血条下的计数永远停在第一个玩家那份。
        LocalPowerContainerSeatSync.OnContextApplied(currentControlledPlayerId.Value, source);
        LocalWakuuRelicRuntime.ProbeAndRecoverSelectorStack($"apply-control-after-{source}", allowRecover: true);
        LocalMultiControlLogger.Info($"控制上下文已更新: {previousNetId?.ToString() ?? "null"} -> {currentControlledPlayerId.Value}, source={source}");
        if (source != "run-launched" && !source.StartsWith("wakuu-", StringComparison.Ordinal))
        {
            NGame.Instance?.AddChildSafely(
                NFullscreenTextVfx.Create(LocalModText.ControlledSlot(
                    LocalSeatLabels.Describe(currentControlledPlayerId.Value))));
        }
    }

    /// <summary>
    /// 改进-1：是否跳过该玩家在**回合开始**的前台切换（等价于跳过其抽牌演出）。
    ///
    /// 本地多控下回合开始会依次把前台切到每个真人玩家、逐个播完自动抽牌动画再切下一个；
    /// 满员时太慢。开启配置后只保留「当前正在看的那位」的演出，其他人不切前台 ——
    /// 原版对非本地玩家（<c>LocalContext.IsMe == false</c>）的 Draw→Hand 本来就不建卡牌节点、
    /// 不做补间（CardPileCmd.GetTweenForCardsChangingPiles 里 <c>IsMe</c> 为假且不涉及 Play 堆
    /// 就直接 continue），所以其抽牌瞬时生效、数据完全照常；之后切到该角色时
    /// <c>RefreshCombatUiForControlledPlayer</c> 会按手牌区重建 UI，手牌完整可见。
    ///
    /// 只在**回合开始**（<c>SetupPlayerTurn</c>）这一条路径上调用：回合结束 / 弃牌
    /// （<c>DoTurnEnd</c> / <c>FlushPlayerHand</c>）不适用本开关，保持既有观感。
    /// 判定口径见 <see cref="TurnStartDrawAnimPolicy"/>。
    /// </summary>
    internal static bool ShouldSkipTurnStartDrawAnimationFor(Player player, string source)
    {
        if (player?.Creature?.CombatState == null)
        {
            return false;
        }

        // 改进-2：后台托管的瓦库形态角色**不由本开关管辖** —— 它的回合开始是否切前台由
        // 「瓦库托管视角」档位统一决定（不跟随 = 已被 WakuuViewPolicy 抑制在前；仅关键节点 = peek；
        // 全程跟随 = 正常切）。不加这条的话 keyNodes 的回合开始跟随会被本开关静默吃掉
        // （实机 marker r107 日志实证：整段 keyNodes 只有本开关的跳过日志、没有任何 turn-start 切前台）。
        if (LocalWakuuRelicRuntime.IsBackgroundHostedWakuu(player))
        {
            return false;
        }

        ulong foregroundPlayerId = LocalSeatSource.ForegroundSeatId();
        if (!TurnStartDrawAnimPolicy.ShouldSkipSwitch(
                toggleEnabled: LocalWakuuAutopilotConfig.SkipTurnStartDrawAnim,
                localMultiControlEnabled: LocalSelfCoopContext.IsEnabled,
                foregroundPlayerId: foregroundPlayerId,
                playerId: player.NetId))
        {
            return false;
        }

        // 日志：每场战斗每人每回合一条，便于核对「谁被跳过了、当时前台是谁」
        int combatIdentity = RuntimeHelpers.GetHashCode(player.Creature.CombatState);
        if (combatIdentity != _skipDrawAnimCombatIdentity)
        {
            _skipDrawAnimCombatIdentity = combatIdentity;
            _skipDrawAnimLogged.Clear();
        }

        int round = player.PlayerCombatState?.TurnNumber ?? -1;
        string key = $"{combatIdentity}:{round}:{player.NetId}";
        if (_skipDrawAnimLogged.Add(key))
        {
            LocalMultiControlLogger.Info(
                $"已跳过回合开始抽牌演出（非前台玩家，改进-1）: player={player.NetId}, "
                + $"foreground={foregroundPlayerId}, round={round}, source={source}");
        }

        return true;
    }

    /// <summary>BUG-39：回合开始整批切换后还原视角的延时（秒）。</summary>
    private const double TurnStartSweepRestoreDelaySeconds = 1.2;

    /// <summary>本批回合开始扫描"开始前的前台席位"（只在批次第一次记录，还原后清空）。</summary>
    private static ulong? _turnStartSweepRestoreTargetId;

    /// <summary>本批最后一次切到的席位（还原时用它判断"用户有没有中途手动切走"）。</summary>
    private static ulong _turnStartSweepLastSwitchedSeatId;

    /// <summary>批次代数：同一批里又发生切换 ⇒ 旧定时器作废，由最后一次负责还原。</summary>
    private static int _turnStartSweepGeneration;

    /// <summary>
    /// BUG-39（2026-11-04）：回合开始是**一整批**逐席位切前台（原版"全员同时行动"，
    /// `CombatManager.SetupPlayerTurn` 会连续给每个玩家调一次）。
    /// 逐个切完不还原 ⇒ 最后一个席位成为前台，玩家从第 2 回合起一睁眼看到的是最后一位真人的视角。
    ///
    /// 这里在每批扫描开始时记下"扫之前是谁"，延时窗口内没有新的切换就把视角还原回去；
    /// 用户中途手动切走（前台不再等于本批最后切到的席位）则放弃还原，绝不抢操作。
    /// 交互式选牌不受影响：`CardSelectForegroundSwitchPatch` 在入口会同步再切一次。
    /// </summary>
    internal static void NoteTurnStartSweepSwitch(
        ulong previousForegroundId,
        ulong switchedToSeatId,
        string source)
    {
        if (!LocalSelfCoopContext.IsEnabled
            || !RunManager.Instance.IsInProgress
            || !CombatManager.Instance.IsInProgress)
        {
            return;
        }

        if (previousForegroundId == 0UL
            || switchedToSeatId == 0UL
            || previousForegroundId == switchedToSeatId)
        {
            return;
        }

        if (!LocalSeatSource.IsLocalSeat(previousForegroundId))
        {
            return;
        }

        if (!_turnStartSweepRestoreTargetId.HasValue)
        {
            _turnStartSweepRestoreTargetId = previousForegroundId;
        }

        _turnStartSweepLastSwitchedSeatId = switchedToSeatId;
        int generation = ++_turnStartSweepGeneration;

        SceneTree? sceneTree = NGame.Instance?.GetTree();
        if (sceneTree == null)
        {
            _turnStartSweepRestoreTargetId = null;
            return;
        }

        sceneTree.CreateTimer(TurnStartSweepRestoreDelaySeconds).Timeout += () =>
        {
            try
            {
                // 同一批又发生过切换 ⇒ 旧定时器作废（由最后那一次负责还原）。
                if (generation != _turnStartSweepGeneration)
                {
                    return;
                }

                ulong? target = _turnStartSweepRestoreTargetId;
                _turnStartSweepRestoreTargetId = null;
                if (!target.HasValue)
                {
                    return;
                }

                if (!LocalSelfCoopContext.IsEnabled
                    || !RunManager.Instance.IsInProgress
                    || !CombatManager.Instance.IsInProgress)
                {
                    return;
                }

                if (!LocalSeatSource.IsLocalSeat(target.Value))
                {
                    return;
                }

                ulong current = LocalSeatSource.ForegroundSeatId();
                // 用户已经手动切走（前台不再等于本批最后切到的席位）⇒ 不抢视角。
                if (current != _turnStartSweepLastSwitchedSeatId || current == target.Value)
                {
                    return;
                }

                NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
                if (combatUi != null)
                {
                    NPlayerHand hand = combatUi.Hand;
                    if (hand.InCardPlay || hand.IsInCardSelection || (NTargetManager.Instance?.IsInSelection ?? false))
                    {
                        return;
                    }
                }

                LocalMultiControlLogger.Info(
                    $"回合开始批量切前台已结束，还原到原视角: {current} -> {target.Value}, source={source}");
                SwitchControlledPlayerTo(target.Value, $"turn-start-sweep-restore-{source}");
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn($"回合开始还原视角失败: {exception.Message}");
            }
        };
    }

    /// <summary>「仅关键节点」peek 后自动切回原视角的延时（秒）。</summary>
    private const double PeekReturnDelaySeconds = 1.2;

    /// <summary>
    /// 改进-2「仅关键节点」peek：瓦库回合开始切过去看一眼后，延时自动切回**原先的真人视角**。
    /// 只在「前台仍是那个瓦库」（说明用户没手动切走）、原前台是本地玩家、且当前无进行中的
    /// 出牌/选牌/瞄准流程时才切回；任一条件不满足就放弃（宁可不切，也不打断用户操作）。
    /// </summary>
    public static void ScheduleReturnToForegroundAfterPeek(
        ulong peekPlayerId,
        ulong? previousPlayerId,
        string source)
    {
        if (!previousPlayerId.HasValue || previousPlayerId.Value == peekPlayerId)
        {
            return;
        }

        SceneTree? sceneTree = NGame.Instance?.GetTree();
        if (sceneTree == null)
        {
            return;
        }

        ulong returnPlayerId = previousPlayerId.Value;
        sceneTree.CreateTimer(PeekReturnDelaySeconds).Timeout += () =>
        {
            try
            {
                if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress)
                {
                    return;
                }

                if (!LocalSeatSource.IsLocalSeat(returnPlayerId))
                {
                    return;
                }

                // 用户已经手动切走（或又切回瓦库自己操作）→ 不抢视角。
                if (!LocalSeatSource.CurrentSeats().IsControlled(peekPlayerId))
                {
                    return;
                }

                NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
                if (combatUi != null)
                {
                    NPlayerHand hand = combatUi.Hand;
                    if (hand.InCardPlay || hand.IsInCardSelection || (NTargetManager.Instance?.IsInSelection ?? false))
                    {
                        return;
                    }
                }

                LocalMultiControlLogger.Info(
                    $"仅关键节点：瓦库回合开始已看过，自动切回原视角: {peekPlayerId} -> {returnPlayerId}, source={source}");
                SwitchControlledPlayerTo(returnPlayerId, $"wakuu-peek-return-{source}");
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn($"仅关键节点自动切回原视角失败: {exception.Message}");
            }
        };
    }

    /// <summary>
    /// 当前前台（受控）玩家——即屏幕上正在显示的那位。
    /// 注意与 <see cref="LocalContext"/> 区分：LocalContext 会为「瓦库后台出牌的动作归属」临时漂移，
    /// 前台归属只认本 mod 的会话状态（第三方 UI 归属用它，见 SecondaryResourceCombatUiOwnerPatch）。
    /// </summary>
    internal static Player? TryGetForegroundPlayer()
    {
        ulong playerId = LocalSeatSource.ForegroundSeatId();
        return playerId == 0UL ? null : TryGetCombatPlayer(playerId);
    }

    /// <summary>
    /// 按玩家ID解析当前战斗中的 Player（仅战斗进行中有效）。供 hook 入队等仅有 NetId 的挂点使用。
    /// </summary>
    internal static Player? TryGetCombatPlayer(ulong playerId)
    {
        if (!RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress)
        {
            return null;
        }

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        if (combatUi == null)
        {
            return null;
        }

        CombatState? combatState = TryGetCombatState(combatUi);
        return combatState?.GetPlayer(playerId);
    }

    /// <summary>
    /// 该席位是否属于**本地多控会话**。
    /// 第三方往局里塞的席位（如 Co-op Bots 的合成 Bot：netId 形如 `0xB07B…`）**不是**我们的席位：
    /// 我们不能切到它、不能替它结束回合、也不能替它报"进入敌方回合"的就绪
    /// —— 那些都由第三方 mod 自己负责（r144：3 席局"回合结束不了"的根因之一就是这层没分开）。
    /// </summary>
    private static bool IsLocalSessionPlayer(Player? player)
    {
        return player != null && LocalSeatSource.IsLocalSeat(player.NetId);
    }

    /// <summary>
    /// 这一席是否**由我们驱动**：本机会话席位 + **临时席位（战神）**。
    ///
    /// 战神**刻意不进** <see cref="LocalSelfCoopContext.LocalPlayerIds"/>（那是大厅席位表），所以
    /// <see cref="IsLocalSessionPlayer"/> 对它恒为 false —— 而它照样在 `CombatState.Players` 里、
    /// 照样计入 `PlayersReadyToEndTurn.Count == State.Players.Count` 这个分母
    /// （见 `HellwarWarGodFactory.EndWarGodTurn` 的注释）。
    ///
    /// r358：结束回合门与"全员无牌可出"收口必须用这个判据。当日实机就是因为两处都用了
    /// `IsLocalSessionPlayer`：① 门里看不到战神手上的牌，误判"全员无牌"；② 收口只结束了两个真人席位
    /// ⇒ 分母 3、只 ready 2 ⇒ 回合链停住、点「结束回合」毫无反应。
    /// </summary>
    private static bool IsLocalDrivenSeat(Player? player)
    {
        return player != null
            && (LocalSeatSource.IsLocalSeat(player.NetId) || LocalSelfCoopContext.IsTemporarySeat(player.NetId));
    }

    public static void TryAutoSwitchAfterEndTurn(ulong endedPlayerId)
    {
        if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress)
        {
            return;
        }

        bool matchedManualEndTurn = TryConsumeManualEndTurnIntent(endedPlayerId);
        SeatRegistry seats = LocalSeatSource.CurrentSeats();
        if (!matchedManualEndTurn && !seats.IsControlled(endedPlayerId))
        {
            LocalMultiControlLogger.Info(
                $"跳过结束回合后自动切人：ended={endedPlayerId}, controlled={seats.ControlledSeatId?.ToString() ?? "null"}, manualMatched={matchedManualEndTurn}");
            return;
        }

        if (CombatManager.Instance.AllPlayersReadyToEndTurn())
        {
            LocalMultiControlLogger.Info("所有角色均已结束回合，跳过自动切换，等待敌方回合推进。");
            return;
        }

        LocalMultiControlLogger.Info($"检测到角色 {endedPlayerId} 结束回合，自动切换到下一位。");
        Callable.From(delegate
        {
            if (TrySwitchToNextOperableNonWakuuPlayerWhenAllWakuuNoPlayableCards(endedPlayerId, "auto-end-turn-all-vakuu-no-cards"))
            {
                return;
            }

            if (TrySwitchToNextPlayablePlayer(endedPlayerId, "auto-end-turn-next-playable"))
            {
                return;
            }

            NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
            CombatState? combatState = combatUi != null ? TryGetCombatState(combatUi) : null;
            if (combatState != null)
            {
                TryEndAllPlayersWhenNoCards(combatState, "auto-end-turn-fallback");
            }
        }).CallDeferred();
    }

    private static bool TrySwitchToNextOperableNonWakuuPlayerWhenAllWakuuNoPlayableCards(ulong currentPlayerId, string source)
    {
        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        CombatState? combatState = combatUi != null ? TryGetCombatState(combatUi) : null;
        if (combatState == null)
        {
            return false;
        }

        if (!AreAllAliveWakuuSeatsWithoutPlayableCard(combatState))
        {
            return false;
        }

        return TrySwitchToNextOperableNonWakuuPlayer(currentPlayerId, source);
    }

    /// <summary>
    /// 「存在活着的瓦库席位，且这些席位当刻**全都无牌可出**」——切换流程三处判定共用（R4 第四刀去重）。
    /// 没有瓦库席位 / 瓦库都死了 / 有任一瓦库还有可出牌 ⇒ false（即不该走"瓦库无牌可出"的兜底）。
    /// 只看瓦库席位：真人席位有没有牌不在这里判。
    /// </summary>
    private static bool AreAllAliveWakuuSeatsWithoutPlayableCard(
        CombatState combatState, Func<Player, bool>? hasPlayableCards = null)
    {
        bool hasAliveWakuu = false;
        foreach (Player player in combatState.Players)
        {
            if (player?.Creature == null || !player.Creature.IsAlive || !LocalSelfCoopContext.IsWakuuEnabled(player.NetId))
            {
                continue;
            }

            hasAliveWakuu = true;
            // r263：托管口径 —— 只剩"托管打不了"的牌 = 当刻无牌可出（否则切人兜底永远不触发）。
            // r286：调用方本 tick 算过就复用（见 TryEndIdleWarGodTurns 的 hasPlayableCards 注释）。
            bool playable = hasPlayableCards != null
                ? hasPlayableCards(player)
                : LocalWakuuRelicRuntime.HasHostedPlayableCards(player, combatState.RoundNumber);
            if (playable)
            {
                return false;
            }
        }

        return hasAliveWakuu;
    }

    private static bool TryAutoSwitchFromWakuuWhenAllWakuuNoPlayableCards(
        CombatState combatState, string source, Func<Player, bool>? hasPlayableCards = null)
    {
        string roundKey = BuildWakuuSwitchRoundKey(combatState.RoundNumber);
        if (WakuuRoundSwitchLedger.HasSwitched(roundKey))
        {
            return false;
        }

        ulong currentPlayerId = Session.CurrentControlledPlayerId ?? LocalContext.NetId ?? 0UL;
        if (currentPlayerId == 0 || !LocalSelfCoopContext.IsWakuuEnabled(currentPlayerId))
        {
            return false;
        }

        if (!AreAllAliveWakuuSeatsWithoutPlayableCard(combatState, hasPlayableCards))
        {
            return false;
        }

        bool switched = TrySwitchToNextOperableNonWakuuPlayer(currentPlayerId, source);
        if (switched)
        {
            WakuuRoundSwitchLedger.MarkSwitched(roundKey);
            LocalMultiControlLogger.Info($"检测到所有瓦库角色无牌可出，已自动切换到非瓦库角色: from={currentPlayerId}");
        }

        return switched;
    }

    public static bool TryAutoSwitchToNonWakuuOncePerRound(string source)
    {
        if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress)
        {
            return false;
        }

        if (!CanSwitchDuringCombat(source))
        {
            return false;
        }

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        CombatState? combatState = combatUi != null ? TryGetCombatState(combatUi) : null;
        if (combatState == null)
        {
            return false;
        }

        RefreshAutoEndTrackingForCombat(combatState);
        string roundKey = BuildWakuuSwitchRoundKey(combatState.RoundNumber);
        if (WakuuRoundSwitchLedger.HasSwitched(roundKey))
        {
            return false;
        }

        ulong currentPlayerId = Session.CurrentControlledPlayerId ?? LocalContext.NetId ?? 0UL;
        if (currentPlayerId == 0 || !LocalSelfCoopContext.IsWakuuEnabled(currentPlayerId))
        {
            return false;
        }

        if (!AreAllAliveWakuuSeatsWithoutPlayableCard(combatState))
        {
            return false;
        }

        bool switched = TrySwitchToNextOperableNonWakuuPlayer(currentPlayerId, $"{source}-once-per-round");
        if (!switched)
        {
            return false;
        }

        WakuuRoundSwitchLedger.MarkSwitched(roundKey);
        LocalMultiControlLogger.Info($"瓦库自动切非瓦库（每回合一次）已触发: round={combatState.RoundNumber}, from={currentPlayerId}, source={source}");
        return true;
    }

    public static void RequestAutoSwitchToNonWakuuOncePerRound(string source)
    {
        if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress)
        {
            return;
        }

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        CombatState? combatState = combatUi != null ? TryGetCombatState(combatUi) : null;
        if (combatState == null || combatState.CurrentSide != CombatSide.Player)
        {
            return;
        }

        RefreshAutoEndTrackingForCombat(combatState);
        string roundKey = BuildWakuuSwitchRoundKey(combatState.RoundNumber);
        if (!WakuuRoundSwitchLedger.TryRegisterPending(roundKey, source))
        {
            return;
        }

        LocalMultiControlLogger.Info($"已登记瓦库自动切非瓦库请求: round={combatState.RoundNumber}, source={source}");
    }

    private static bool CanSwitchDuringCombat(string source)
    {
        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        if (combatUi == null)
        {
            LocalMultiControlLogger.Info($"忽略切换请求({source})：战斗UI未就绪。");
            return false;
        }

        NPlayerHand hand = combatUi.Hand;
        if (hand.InCardPlay || hand.IsInCardSelection || (NTargetManager.Instance?.IsInSelection ?? false))
        {
            // 风险点：在拖牌、目标选择、选牌UI过程中切换，会把 NCardPlay/选择上下文中途打断，
            // 容易触发 NMouseCardPlay._ExitTree 空引用，以及动作队列进入 cancel-all 状态。
            LocalMultiControlLogger.Info($"忽略切换请求({source})：当前存在进行中的出牌/选牌操作。");
            return false;
        }

        ActionSynchronizerCombatState combatSyncState = RunManager.Instance.ActionQueueSynchronizer.CombatState;
        if (combatSyncState != ActionSynchronizerCombatState.PlayPhase)
        {
            // 风险点：非 PlayPhase 期间切换 owner，动作会被延迟/拒绝入队，造成“按牌无反应”。
            LocalMultiControlLogger.Info($"忽略切换请求({source})：战斗同步阶段={combatSyncState}。");
            return false;
        }

        CombatState? combatState = TryGetCombatState(combatUi);
        if (combatState == null || combatState.CurrentSide != CombatSide.Player)
        {
            LocalMultiControlLogger.Info($"忽略切换请求({source})：当前不在玩家出牌阶段。");
            return false;
        }

        return true;
    }

    private static bool TrySwitchCombatPlayer(bool next, string source)
    {
        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        if (combatUi == null)
        {
            return false;
        }

        CombatState? combatState = TryGetCombatState(combatUi);
        if (combatState == null)
        {
            return false;
        }

        // 只在我们自己的席位之间切换：第三方席位（Co-op Bots 合成 Bot）不是本地会话成员，切过去必然失败
        // （r144 实机日志：`尝试设置当前操控角色失败：玩家 12716757972810793218 不在会话中`）。
        List<ulong> combatPlayerIds = combatState.Players
            .Select((player) => player.NetId)
            .Where((playerId) => LocalSeatSource.IsLocalSeat(playerId))
            .Distinct()
            .ToList();
        if (combatPlayerIds.Count < 2)
        {
            // 风险点：当前实现只保证“双角色本地多控”，人数异常时继续切换会引入不可预期 owner 绑定。
            LocalMultiControlLogger.Warn($"战斗角色切换需要至少2名玩家，当前数量={combatPlayerIds.Count}");
            return false;
        }

        ulong currentPlayerId = Session.CurrentControlledPlayerId ?? LocalContext.NetId ?? combatPlayerIds[0];
        // R4 第二刀：下标解析与"±1 步"的取模提成纯逻辑（SwitchTargetPolicy，可单测）。
        ulong? singleStepTarget = SwitchTargetPolicy.SingleStep(combatPlayerIds, currentPlayerId, next);
        if (singleStepTarget == null)
        {
            return false;
        }

        ulong targetPlayerId = singleStepTarget.Value;
        if (targetPlayerId == currentPlayerId)
        {
            return false;
        }

        if (!Session.TrySetCurrentPlayer(targetPlayerId))
        {
            return false;
        }

        ApplyControlContext(source);
        return true;
    }

    private static bool TrySwitchToNextOperableNonWakuuPlayer(ulong currentPlayerId, string source)
    {
        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        if (combatUi == null)
        {
            return false;
        }

        CombatState? combatState = TryGetCombatState(combatUi);
        if (combatState == null)
        {
            return false;
        }

        // 只在我们自己的席位之间切换：第三方席位（Co-op Bots 合成 Bot）不是本地会话成员，切过去必然失败
        // （r144 实机日志：`尝试设置当前操控角色失败：玩家 12716757972810793218 不在会话中`）。
        List<ulong> combatPlayerIds = combatState.Players
            .Select((player) => player.NetId)
            .Where((playerId) => LocalSeatSource.IsLocalSeat(playerId))
            .Distinct()
            .ToList();
        if (combatPlayerIds.Count < 2)
        {
            return false;
        }

        // R4 第二刀：环形候选顺序提成纯逻辑（SwitchTargetPolicy，可单测）；游戏侧判据仍留在循环里。
        foreach (ulong targetPlayerId in SwitchTargetPolicy.CandidateOrder(combatPlayerIds, currentPlayerId))
        {
            Player? targetPlayer = combatState.GetPlayer(targetPlayerId);
            if (targetPlayer?.Creature == null || !targetPlayer.Creature.IsAlive)
            {
                continue;
            }

            if (CombatManager.Instance.IsPlayerReadyToEndTurn(targetPlayer))
            {
                continue;
            }

            if (LocalSelfCoopContext.IsWakuuEnabled(targetPlayerId))
            {
                continue;
            }

            if (!Session.TrySetCurrentPlayer(targetPlayerId))
            {
                return false;
            }

            ApplyControlContext(source);
            LocalMultiControlLogger.Info($"结束回合后优先切换到可操作非瓦库角色: {currentPlayerId} -> {targetPlayerId}");
            return true;
        }

        return false;
    }

    private static bool TrySwitchToNextPlayablePlayer(ulong currentPlayerId, string source)
    {
        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        if (combatUi == null)
        {
            return false;
        }

        CombatState? combatState = TryGetCombatState(combatUi);
        if (combatState == null)
        {
            return false;
        }

        // 只在我们自己的席位之间切换：第三方席位（Co-op Bots 合成 Bot）不是本地会话成员，切过去必然失败
        // （r144 实机日志：`尝试设置当前操控角色失败：玩家 12716757972810793218 不在会话中`）。
        List<ulong> combatPlayerIds = combatState.Players
            .Select((player) => player.NetId)
            .Where((playerId) => LocalSeatSource.IsLocalSeat(playerId))
            .Distinct()
            .ToList();
        if (combatPlayerIds.Count < 2)
        {
            return false;
        }

        // R4 第二刀：环形候选顺序提成纯逻辑（SwitchTargetPolicy，可单测）；游戏侧判据仍留在循环里。
        foreach (ulong targetPlayerId in SwitchTargetPolicy.CandidateOrder(combatPlayerIds, currentPlayerId))
        {
            Player? targetPlayer = combatState.GetPlayer(targetPlayerId);
            if (targetPlayer?.Creature == null || !targetPlayer.Creature.IsAlive)
            {
                continue;
            }

            if (CombatManager.Instance.IsPlayerReadyToEndTurn(targetPlayer))
            {
                continue;
            }

            // r263：托管口径 —— 只剩"托管打不了"的牌不算"有牌可出"，不该作为切人目标。
            if (!LocalWakuuRelicRuntime.HasHostedPlayableCards(targetPlayer, combatState.RoundNumber))
            {
                continue;
            }

            if (!Session.TrySetCurrentPlayer(targetPlayerId))
            {
                return false;
            }

            ApplyControlContext(source);
            LocalMultiControlLogger.Info($"结束回合后已切换到下一个可出牌角色: {currentPlayerId} -> {targetPlayerId}");
            return true;
        }

        return false;
    }

    private static string BuildWakuuSwitchRoundKey(int roundNumber)
    {
        // 回合键 = 战斗身份 + 回合号（格式与原实现逐字一致，见 WakuuRoundSwitchLedger.BuildRoundKey）。
        return WakuuRoundSwitchLedger.BuildRoundKey(_lastAutoEndCombatIdentity, roundNumber);
    }

    private static bool TryConsumeManualEndTurnIntent(ulong endedPlayerId)
    {
        if (!_pendingManualEndTurnPlayerId.HasValue)
        {
            return false;
        }

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        CombatState? combatState = combatUi != null ? TryGetCombatState(combatUi) : null;
        int round = combatState?.RoundNumber ?? -1;
        bool roundMatches = _pendingManualEndTurnRound < 0 || _pendingManualEndTurnRound == round;
        bool matched = roundMatches && _pendingManualEndTurnPlayerId.Value == endedPlayerId;

        if (!matched && round != _pendingManualEndTurnRound)
        {
            _pendingManualEndTurnPlayerId = null;
            _pendingManualEndTurnRound = -1;
            return false;
        }

        if (!matched)
        {
            return false;
        }

        _pendingManualEndTurnPlayerId = null;
        _pendingManualEndTurnRound = -1;
        return true;
    }

    private static void TryConsumePendingWakuuAutoSwitch(CombatState combatState)
    {
        string currentRoundKey = BuildWakuuSwitchRoundKey(combatState.RoundNumber);
        // 台账负责"无请求 / 跨回合作废 / 名额已用"三种作废判定；命中则保留请求等下一步执行。
        if (!WakuuRoundSwitchLedger.IsPendingValidFor(currentRoundKey))
        {
            return;
        }

        if (LocalManualPlayGuard.IsActive)
        {
            // 玩家正在手动打牌 → 先不动，请求保留（开关条件消失后下一 tick 再消费）。
            return;
        }

        bool switched = TryAutoSwitchToNonWakuuOncePerRound($"{WakuuRoundSwitchLedger.PendingSource}-retry");
        if (!switched)
        {
            // 切换失败 ⇒ 请求保留，后续 tick 继续尝试（原实现口径）。
            return;
        }

        WakuuRoundSwitchLedger.ClearPending();
    }

    private static CombatState? TryGetCombatState(NCombatUi combatUi)
    {
        return AccessTools.Field(typeof(NEndTurnButton), "_combatState")?.GetValue(combatUi.EndTurnButton) as CombatState;
    }

    private static bool IsCombatUiInPickFlow()
    {
        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        if (combatUi == null)
        {
            return false;
        }

        NPlayerHand hand = combatUi.Hand;
        return hand.InCardPlay || hand.IsInCardSelection || (NTargetManager.Instance?.IsInSelection ?? false);
    }

    private const int MaxCombatUiRefreshDeferTries = 40;
    private static ulong? _pendingCombatUiRefreshTarget;
    private static int _pendingCombatUiRefreshTries;
    private static long _lastPendingCombatUiRefreshLogMs;
    private const long PendingCombatUiRefreshLogIntervalMs = 1500L;

    /// <summary>
    /// 控制上下文已切换但战斗UI因进行中的出牌/选牌流程暂时无法重建时，把刷新延后到流程结束后执行，
    /// 不再回滚上下文。延后补刷会顺带重跑 ReevaluateEndTurnButtonState，避免切人后回合结束按钮消失/状态陈旧。
    ///
    /// r263：改为 <c>internal</c> —— 托管出牌异常后的**手牌 UI 重建**也走这条（唯一实现，
    /// 天然满足"不在出牌/选牌中才重建、超次数放弃"的 r111 约束），见
    /// <c>LocalWakuuRelicRuntime.CleanupStuckPlayAreaNode</c>。
    /// </summary>
    internal static void ScheduleDeferredCombatUiRefresh(ulong targetPlayerId)
    {
        if (_pendingCombatUiRefreshTarget == targetPlayerId)
        {
            return;
        }

        _pendingCombatUiRefreshTarget = targetPlayerId;
        _pendingCombatUiRefreshTries = 0;
        Callable.From(RunDeferredCombatUiRefresh).CallDeferred();
        LocalMultiControlLogger.Info($"控制上下文已切换，战斗UI刷新顺延到选牌/出牌流程结束后: player={targetPlayerId}");
    }

    private static void RunDeferredCombatUiRefresh()
    {
        ulong? target = _pendingCombatUiRefreshTarget;
        _pendingCombatUiRefreshTarget = null;
        if (!target.HasValue)
        {
            return;
        }

        if (_pendingCombatUiRefreshTries >= MaxCombatUiRefreshDeferTries)
        {
            LocalMultiControlLogger.Warn($"战斗UI延后补刷已达上限，放弃: player={target.Value}, tries={_pendingCombatUiRefreshTries}");
            return;
        }

        if (IsCombatUiInPickFlow())
        {
            _pendingCombatUiRefreshTries++;
            long nowMs = (long)Time.GetTicksMsec();
            if (nowMs - _lastPendingCombatUiRefreshLogMs >= PendingCombatUiRefreshLogIntervalMs)
            {
                _lastPendingCombatUiRefreshLogMs = nowMs;
                LocalMultiControlLogger.Info($"战斗UI延后补刷等待中，流程仍占用: player={target.Value}, tries={_pendingCombatUiRefreshTries}");
            }

            _pendingCombatUiRefreshTarget = target;
            Callable.From(RunDeferredCombatUiRefresh).CallDeferred();
            return;
        }

        if (!RefreshCombatUiForControlledPlayer(target.Value) && IsCombatUiInPickFlow())
        {
            _pendingCombatUiRefreshTries++;
            _pendingCombatUiRefreshTarget = target;
            _lastPendingCombatUiRefreshLogMs = (long)Time.GetTicksMsec();
            Callable.From(RunDeferredCombatUiRefresh).CallDeferred();
        }
    }

    private static bool RefreshCombatUiForControlledPlayer(ulong playerId)
    {
        if (!CombatManager.Instance.IsInProgress)
        {
            return true;
        }

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        if (combatUi == null)
        {
            return true;
        }

        CombatState? combatState = TryGetCombatState(combatUi);
        if (combatState == null)
        {
            return true;
        }

        Player? player = combatState.GetPlayer(playerId);
        if (player == null)
        {
            LocalMultiControlLogger.Warn($"刷新战斗UI失败：未找到玩家 {playerId}");
            return false;
        }

        try
        {
            if (IsCombatUiInPickFlow())
            {
                LocalMultiControlLogger.Info($"战斗UI刷新延后：当前有进行中的出牌/选牌操作，player={playerId}");
                return false;
            }

            NPlayerHand hand = combatUi.Hand;
            CardPile handPile = PileType.Hand.GetPile(player);
            AccessTools.Field(typeof(NEndTurnButton), "_playerHand")?.SetValue(combatUi.EndTurnButton, handPile);
            combatUi.DrawPile.Initialize(player);
            combatUi.DiscardPile.Initialize(player);
            combatUi.ExhaustPile.Initialize(player);

            hand.CancelAllCardPlay();
            foreach (Node child in hand.CardHolderContainer.GetChildren().ToList())
            {
                if (child is not NCardHolder holder || !GodotObject.IsInstanceValid(holder))
                {
                    continue;
                }

                try
                {
                    hand.RemoveCardHolder(holder);
                }
                catch
                {
                    // 防御性兜底：历史日志中该处出现过节点生命周期竞争（已释放对象被二次访问）。
                    // 这里保留最小破坏的强制移除路径，后续请谨慎改动该分支。
                    holder.GetParent()?.RemoveChild(holder);
                    holder.QueueFreeSafely();
                }
            }

            foreach (CardModel card in handPile.Cards)
            {
                NCard? cardNode = NCard.Create(card);
                if (cardNode != null)
                {
                    hand.Add(cardNode);
                }
            }

            hand.ForceRefreshCardIndices();
            RefreshCombatEnergyUi(combatUi, player);
            ReevaluateEndTurnButtonState(combatUi, combatState, player);
            LocalMultiControlLogger.Info($"战斗UI已刷新到当前角色 {playerId}，手牌数量={handPile.Cards.Count}");
            return true;
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"刷新战斗UI失败: {exception.Message}");
            return false;
        }
    }

    private static void RefreshCombatEnergyUi(NCombatUi combatUi, Player player)
    {
        NEnergyCounter? oldEnergyCounter = AccessTools.Field(typeof(NCombatUi), "_energyCounter")?.GetValue(combatUi) as NEnergyCounter;
        PlayerCombatState? playerCombatState = player.PlayerCombatState;
        if (!_combatEnergyContainerDefaultPosition.HasValue)
        {
            _combatEnergyContainerDefaultPosition = combatUi.EnergyCounterContainer.Position;
        }

        if (oldEnergyCounter != null)
        {
            oldEnergyCounter.QueueFreeSafely();
        }

        NEnergyCounter? newEnergyCounter = NEnergyCounter.Create(player);
        if (newEnergyCounter != null)
        {
            Vector2 targetPosition = player.Character.ShouldAlwaysShowStarCounter
                ? new Vector2(100f, 806f)
                : _combatEnergyContainerDefaultPosition ?? combatUi.EnergyCounterContainer.Position;
            combatUi.EnergyCounterContainer.SetPosition(targetPosition, keepOffsets: true);
            combatUi.EnergyCounterContainer.AddChildSafely(newEnergyCounter);
            AccessTools.Field(typeof(NCombatUi), "_energyCounter")?.SetValue(combatUi, newEnergyCounter);
        }

        // 辉星计数器在能量球之前处理：它现在常驻战斗UI，与「随时会被重建的能量球」解耦（r99）。
        EnsureStarCounterDisplay(combatUi, player, recreate: true);

        // 第三方次级资源计数器（RitsuLib 框架，如 LexNinja2 的蕾克拉）只会跟着 CombatStateChanged 刷新，
        // 我们切前台不走那个事件 → 切到别的角色后它仍显示上一个角色的资源，这里主动补一次刷新（r100）。
        LocalThirdPartySecondaryResourceBridge.RefreshCombatUiForPlayer(combatUi, player);

        // 愚者的「箭 / 旋律」战斗UI（NFoolCombatUi）：原版只在 NCombatUi.Activate 时按当时的前台
        // Initialize 一次，之后不重绑也不隐藏 ⇒ 切到别的角色仍显示愚者那份（r361）。
        EnsureFoolCombatUiForPlayer(combatUi, player);
    }

    /// <summary>
    /// 让愚者的「箭 / 旋律」战斗UI（<see cref="NFoolCombatUi"/>）跟随**当前前台玩家**（r361）。
    ///
    /// 原版行为（单人局够用、本地多控下错）：
    /// - <c>NCombatUi.Activate</c> 里 <c>_foolCombatUi.Initialize(LocalContext.GetMe(state))</c> —— **只在战斗开始**
    ///   按那一刻的前台绑定一次；我们切人不重建它，于是永远显示战斗开始时那位（实机：切到谁都显示愚者那份）；
    /// - <c>RefreshVisibility()</c> 只有"从 false 置 true"的分支，**没有置 false 的路径** ⇒ 一旦显示就永不消失；
    /// - <c>Initialize</c> 里的订阅被 <c>_isListeningToCombatState</c> 挡住（与 <c>NStarCounter</c> 同款老坑），
    ///   直接再调一次 Initialize 不会重订阅，只会换掉 <c>_player</c>。
    ///
    /// 修法（与 <c>RefreshStarCounterForPlayer</c> 同口径）：
    /// ① 退订旧玩家的 <c>ArrowsChanged</c>（两个处理器：UpdateArrows / 无参 RefreshVisibility）；
    /// ② 反射写 <c>_player</c> = 前台玩家（**不动**全局 <c>CombatStateChanged</c> 订阅 —— 它读的也是 <c>_player</c>，
    ///    换过之后自然跟着新玩家，且不会重复订阅）；
    /// ③ 订阅新玩家的 <c>ArrowsChanged</c>；
    /// ④ 主动跑一次 UpdateArrows / SetMelodyAmounts 把旧玩家的箭与旋律节点清掉、按新玩家重建；
    /// ⑤ 可见性由我们算（原版只置 true）：前台不是愚者且没有箭/旋律 ⇒ 隐藏。
    /// </summary>
    private static void EnsureFoolCombatUiForPlayer(NCombatUi combatUi, Player player)
    {
        try
        {
            if (AccessTools.Field(typeof(NCombatUi), "_foolCombatUi")?.GetValue(combatUi) is not NFoolCombatUi foolUi
                || !GodotObject.IsInstanceValid(foolUi))
            {
                return;
            }

            ulong? boundPlayerId = TryGetFoolCombatUiPlayerId(foolUi);
            if (boundPlayerId != player.NetId)
            {
                RebindFoolCombatUi(foolUi, player);
                if (_combatEnergyDiagKeys.Add($"fool:{player.NetId}:bind"))
                {
                    LocalMultiControlLogger.Info(
                        $"愚者战斗UI已重绑到当前角色: {boundPlayerId?.ToString() ?? "null"} -> {player.NetId}");
                }
            }

            int arrowCount = player.PlayerCombatState?.Arrows.Count ?? 0;
            bool hasMelody = HasAnyMelody(player);
            bool shouldShow = player.Character is Fool || arrowCount > 0 || hasMelody;
            if (foolUi.Visible != shouldShow)
            {
                foolUi.Visible = shouldShow;
                if (_combatEnergyDiagKeys.Add($"fool:{player.NetId}:visible:{shouldShow}"))
                {
                    LocalMultiControlLogger.Info(
                        $"愚者战斗UI可见性跟随当前角色: player={player.NetId}, visible={shouldShow}, "
                        + $"愚者={player.Character is Fool}, 箭={arrowCount}, 旋律={hasMelody}");
                }
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"愚者战斗UI跟随前台失败: player={player.NetId}, error={exception.Message}");
        }
    }

    /// <summary>读取愚者战斗UI当前绑定的玩家（取不到返回 null，不抛异常）。</summary>
    private static ulong? TryGetFoolCombatUiPlayerId(NFoolCombatUi foolUi)
    {
        try
        {
            return (AccessTools.Field(typeof(NFoolCombatUi), "_player")?.GetValue(foolUi) as Player)?.NetId;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 把愚者战斗UI重绑到指定玩家（详见 <see cref="EnsureFoolCombatUiForPlayer"/> 的 ①②③④）。
    /// 只动 <c>ArrowsChanged</c>（按玩家的每玩家事件）与 <c>_player</c> 字段；
    /// 全局 <c>CombatStateChanged</c> 保持单次订阅不动（处理器读 <c>_player</c>，换过就跟着新玩家）。
    /// </summary>
    private static void RebindFoolCombatUi(NFoolCombatUi foolUi, Player player)
    {
        MethodInfo? updateArrowsMethod = AccessTools.Method(typeof(NFoolCombatUi), "UpdateArrows");
        MethodInfo? refreshVisibilityMethod = AccessTools.Method(
            typeof(NFoolCombatUi), "RefreshVisibility", Type.EmptyTypes);
        Action? updateArrows = updateArrowsMethod == null
            ? null
            : (Action)Delegate.CreateDelegate(typeof(Action), foolUi, updateArrowsMethod);
        Action? refreshVisibility = refreshVisibilityMethod == null
            ? null
            : (Action)Delegate.CreateDelegate(typeof(Action), foolUi, refreshVisibilityMethod);

        if (AccessTools.Field(typeof(NFoolCombatUi), "_player")?.GetValue(foolUi) is Player previous
            && previous.PlayerCombatState != null)
        {
            if (updateArrows != null)
            {
                previous.PlayerCombatState.ArrowsChanged -= updateArrows;
            }

            if (refreshVisibility != null)
            {
                previous.PlayerCombatState.ArrowsChanged -= refreshVisibility;
            }
        }

        AccessTools.Field(typeof(NFoolCombatUi), "_player")?.SetValue(foolUi, player);

        // 原版 Initialize 已被 _isListeningToCombatState 挡住，订阅要我们自己补。
        if (AccessTools.Field(typeof(NFoolCombatUi), "_isListeningToCombatState")?.GetValue(foolUi) is true
            && player.PlayerCombatState != null)
        {
            if (updateArrows != null)
            {
                player.PlayerCombatState.ArrowsChanged += updateArrows;
            }

            if (refreshVisibility != null)
            {
                player.PlayerCombatState.ArrowsChanged += refreshVisibility;
            }
        }

        // 旧玩家的箭 / 旋律节点必须在换绑后重建，否则两个愚者会叠在一起显示。
        updateArrowsMethod?.Invoke(foolUi, Array.Empty<object>());
        AccessTools.Method(typeof(NFoolCombatUi), "SetMelodyAmounts")?.Invoke(foolUi, Array.Empty<object>());
    }

    /// <summary>
    /// 当前是否持有任意一条愚者旋律（Wah / Cho / Ki，与原版 <c>NFoolCombatUi.MelodyTags</c> 同口径）。
    /// 0.115 起原版 <c>MelodyCmd.PlayedThisTurn</c> 被 <c>HasMelody</c> 取代（UI 也是这么判的），
    /// 语义从"本回合打出过"变成"当前持有"—— 旋律本来每回合清空，可见性判断不受影响。
    /// </summary>
    private static bool HasAnyMelody(Player player)
    {
        try
        {
            return MelodyCmd.HasMelody(player, CardTag.Wah)
                   || MelodyCmd.HasMelody(player, CardTag.Cho)
                   || MelodyCmd.HasMelody(player, CardTag.Ki);
        }
        catch
        {
            return false;
        }
    }

    private static void RefreshTopBarForControlledPlayer(ulong playerId)
    {
        NTopBar? topBar = NRun.Instance?.GlobalUi?.TopBar;
        NRun? runNode = NRun.Instance;
        RunState? runState = RunManager.Instance.DebugOnlyGetState();
        if (topBar == null || runState == null || runNode?.GlobalUi == null)
        {
            return;
        }

        Player? player = runState.GetPlayer(playerId);
        if (player == null)
        {
            return;
        }

        try
        {
            RefreshTopBarDeck(topBar.Deck, player);
            topBar.Gold.Initialize(player);
            topBar.Hp.Initialize(player);
            foreach (Node child in topBar.Portrait.GetChildren())
            {
                child.QueueFreeSafely();
            }

            topBar.Portrait.Initialize(player);

            NPotionContainerPatch.TryBindPotionContainerToPlayer(runNode.GlobalUi.TopBar.PotionContainer, runState, playerId);

            // 注意：遗物刷新必须先清理旧节点再重建，避免切人后叠层。
            NRelicInventoryPatch.TryRebuildRelicInventoryToPlayer(runNode.GlobalUi.RelicInventory, runState, playerId);
            AccessTools.Method(typeof(MegaCrit.Sts2.Core.Nodes.Relics.NRelicInventory), "UpdateNavigation")
                ?.Invoke(runNode.GlobalUi.RelicInventory, Array.Empty<object>());
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"刷新顶部栏失败: {exception.Message}");
        }
    }

    public static void RefreshCombatEnergyForCurrentPlayer(string source)
    {
        if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress)
        {
            return;
        }

        // r97：入战瞬间 CombatManager.IsInProgress 还是 false（CombatSetUp 事件早于战斗真正开始，
        // 见日志 7838「Combat started」在 OnCombatSetUp 之后），原门禁会让这三次刷新**全部空转**
        // （r96 日志实证：一条「入战能量显示已刷新」都没有）。此时原版 NCombatUi.Activate 已经建好
        // 能量球容器、PlayerCombatState 也已就绪，放宽到「战斗房已进入 ActiveCombat」即可安全刷新。
        CombatRoomMode? roomMode = NCombatRoom.Instance?.Mode;
        if (!CombatManager.Instance.IsInProgress && roomMode != CombatRoomMode.ActiveCombat)
        {
            return;
        }

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        CombatState? combatState = combatUi != null ? TryGetCombatState(combatUi) : null;
        if (combatUi == null || combatState == null)
        {
            return;
        }

        // 入战刷新目标 = 当前受控玩家（此时手牌还没发出来，读不到真实手牌归属；
        // 手牌随后按同一受控玩家抽出，两者一致。真出错由回合开始的归属核对兜底）。
        ulong playerId = Session.CurrentControlledPlayerId
            ?? LocalContext.NetId
            ?? LocalSelfCoopContext.PrimaryPlayerId;
        Player? player = combatState.GetPlayer(playerId);
        if (player == null)
        {
            return;
        }

        try
        {
            RefreshCombatEnergyUi(combatUi, player);
            LocalMultiControlLogger.Info($"入战能量显示已刷新: player={playerId}, source={source}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"入战能量显示刷新失败: player={playerId}, source={source}, error={exception.Message}");
        }
    }

    /// <summary>每场战斗入战时清一次能量归属诊断去重，避免同一 key 在后续战斗中不再打日志。</summary>
    public static void ResetCombatUiDiagnostics(string source)
    {
        _combatEnergyDiagKeys.Clear();
        // r111/r112（BUG-7）：手牌顺序诊断的跟踪状态也每场清一次，避免跨战斗被历史签名压掉。
        _handOrderDiagSignature = string.Empty;
        _handOrderDiagFirstSeenMs = 0L;
        _handOrderDiagLoggedSignature = string.Empty;
        // r405：补建跳过（该牌正在打出）的日志去重也每场清一次，否则同一张牌名只会在第一场留下证据。
        _midPlayRepairSkipLogged.Clear();
        _midPlayRepairSkipSummaryKey = string.Empty;
        // r406：同一件事在"差异诊断"侧的日志去重（缺失的全是正在打出的牌）同样每场清一次。
        _handMidPlayWindowLogged.Clear();
        LocalMultiControlLogger.Info($"战斗UI归属诊断已重置: source={source}");
    }

    /// <summary>
    /// 延迟到下一帧再核对一次能量归属（回合开始瞬间手牌可能还没发出来，帧末才有真实手牌可判）。
    /// </summary>
    public static void ScheduleEnsureCombatEnergyMatchesHand(string source)
    {
        try
        {
            Callable.From(() => EnsureCombatEnergyMatchesHand(source)).CallDeferred();
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"排程能量归属核对失败: source={source}, error={exception.Message}");
        }
    }

    /// <summary>
    /// 保证能量球与当前展示的手牌同属一个玩家（BUG-1：战斗第一回合能量不同步）。
    /// 不变量：能量球所属玩家 == 手牌所属玩家；不一致时按「手牌归属 &gt; 受控玩家」重建能量球。
    /// 手牌归属**直接读手牌区里实际卡牌的持有者**（r97 修正：不能用入战瞬间的 LocalContext 当基准——
    /// 原版 NCombatUi.Activate 按入战瞬间的 me 建能量球，而手牌是开战后按「当前受控玩家」抽出来的，
    /// 入战前停在瓦库角色、入战后切回真人时两者必然分家；r96 正是基准取错所以一次都没校正）。
    /// 只在检测到不一致时动手；取不到归属信息时一律不改（不做无依据的重建）。
    /// </summary>
    public static void EnsureCombatEnergyMatchesHand(string source)
    {
        if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress)
        {
            return;
        }

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        CombatState? combatState = combatUi != null ? TryGetCombatState(combatUi) : null;
        if (combatUi == null || combatState == null)
        {
            return;
        }

        ulong? handPlayerId = TryGetDisplayedHandPlayerId(combatUi, out string handSource);
        ulong? energyPlayerId = TryGetCombatEnergyPlayerId(combatUi);
        ulong? controlledPlayerId = Session.CurrentControlledPlayerId ?? LocalContext.NetId;

        NStarCounter? starCounter = TryGetStarCounter(combatUi);
        ulong? starPlayerId = starCounter != null ? TryGetStarCounterPlayerId(starCounter) : null;

        if (_combatEnergyDiagKeys.Add($"{source}:round{combatState.RoundNumber}"))
        {
            LocalMultiControlLogger.Info(
                $"战斗能量归属核对: 能量={energyPlayerId?.ToString() ?? "null"}, "
                + $"辉星={starPlayerId?.ToString() ?? "null"}, "
                + $"手牌={handPlayerId?.ToString() ?? "null"}({handSource}), "
                + $"受控={controlledPlayerId?.ToString() ?? "null"}, round={combatState.RoundNumber}, source={source}");
        }

        if (CombatEnergyOwnership.TryResolveMismatch(energyPlayerId, handPlayerId, controlledPlayerId, out ulong targetPlayerId))
        {
            Player? target = combatState.GetPlayer(targetPlayerId);
            if (target == null)
            {
                return;
            }

            try
            {
                // 能量球重建会顺带把辉星计数器一起重绑（同一个函数里处理）。
                RefreshCombatEnergyUi(combatUi, target);
                LocalMultiControlLogger.Warn(
                    $"战斗能量归属不一致已校正: 能量={energyPlayerId?.ToString() ?? "null"}, "
                    + $"辉星={starPlayerId?.ToString() ?? "null"}, "
                    + $"手牌={handPlayerId?.ToString() ?? "null"}({handSource}), 受控={controlledPlayerId?.ToString() ?? "null"} "
                    + $"→ 重建为 {targetPlayerId}, source={source}");
            }
            catch (Exception exception)
            {
                LocalMultiControlLogger.Warn(
                    $"战斗能量归属校正失败: target={targetPlayerId}, source={source}, error={exception.Message}");
            }

            return;
        }

        // 能量一致时仍要单独核对辉星：辉星是另一个节点，可以单独分家（储君/Regent 的第二资源）。
        ulong? starTarget = handPlayerId ?? controlledPlayerId;
        if (starCounter == null || !starTarget.HasValue || starPlayerId == starTarget)
        {
            return;
        }

        Player? starPlayer = combatState.GetPlayer(starTarget.Value);
        if (starPlayer == null)
        {
            return;
        }

        EnsureStarCounterDisplay(combatUi, starPlayer, recreate: false);
        LocalMultiControlLogger.Warn(
            $"辉星归属不一致已校正: 辉星={starPlayerId?.ToString() ?? "null"} → {starTarget.Value}, "
            + $"手牌={handPlayerId?.ToString() ?? "null"}({handSource}), 受控={controlledPlayerId?.ToString() ?? "null"}, source={source}");
    }

    /// <summary>
    /// 读「当前手牌区里真实展示的是谁的牌」——遍历手牌 holder 取第一张牌的持有者。
    /// 这是唯一可靠的基准（比任何上下文/追踪变量都准）；手牌为空时返回 null（交给受控玩家兜底）。
    /// </summary>
    private static ulong? TryGetDisplayedHandPlayerId(NCombatUi combatUi, out string source)
    {
        source = "none";
        try
        {
            foreach (Node child in combatUi.Hand.CardHolderContainer.GetChildren())
            {
                if (child is not NCardHolder holder || !GodotObject.IsInstanceValid(holder))
                {
                    continue;
                }

                Player? owner = holder.CardNode?.Model?.Owner;
                if (owner != null)
                {
                    source = "cardOwner";
                    return owner.NetId;
                }
            }

            source = "emptyHand";
            return null;
        }
        catch (Exception exception)
        {
            source = "error";
            LocalMultiControlLogger.Warn($"读取手牌归属失败: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// 保证辉星计数器（储君/Regent 第二资源）存在、挂在**战斗UI**下、绑定到目标玩家并正确显示（r99）。
    ///
    /// 为什么不塞进能量球：能量球每次切角色都会重建并 QueueFree 旧的，辉星计数器作为它的子节点
    /// 极易被一并带走（实机表现：单人储君正常，本地多控下辉星**完全不显示**——正是我们接管 UI 之后）。
    /// 这里改为常驻战斗UI（= 场景里的原始父节点，锚点相对全屏，位置就是 star_counter.tscn 里设计的位置），
    /// 生命周期与能量球彻底解耦；重建时直接从场景实例化，避免继承旧节点被反复 Reparent 后的排布。
    /// </summary>
    private static void EnsureStarCounterDisplay(NCombatUi combatUi, Player player, bool recreate)
    {
        try
        {
            NStarCounter? starCounter = TryGetStarCounter(combatUi);
            bool invalid = starCounter == null
                || !GodotObject.IsInstanceValid(starCounter)
                || starCounter.GetParent() != combatUi;
            if (recreate || invalid)
            {
                NStarCounter? fresh = CreateStarCounter();
                if (fresh == null)
                {
                    LocalMultiControlLogger.Warn("辉星计数器重建失败：场景实例化返回 null（改动已跳过，不影响战斗）。");
                    return;
                }

                if (starCounter != null && GodotObject.IsInstanceValid(starCounter) && starCounter.GetParent() == combatUi)
                {
                    starCounter.QueueFreeSafely();
                }

                combatUi.AddChildSafely(fresh);
                AccessTools.Field(typeof(NCombatUi), "_starCounter")?.SetValue(combatUi, fresh);
                starCounter = fresh;
            }

            RefreshStarCounterForPlayer(starCounter!, player);
            bool shouldShow = player.Character.ShouldAlwaysShowStarCounter
                || (player.PlayerCombatState?.Stars ?? 0) > 0;
            starCounter!.Visible = shouldShow;

            if (_combatEnergyDiagKeys.Add($"star:{player.NetId}"))
            {
                LocalMultiControlLogger.Info(
                    $"辉星计数器就绪: player={player.NetId}, alwaysShow={player.Character.ShouldAlwaysShowStarCounter}, "
                    + $"stars={player.PlayerCombatState?.Stars ?? -1}, visible={starCounter.Visible}, "
                    + $"parent={starCounter.GetParent()?.Name.ToString() ?? "null"}, "
                    + $"pos={starCounter.GlobalPosition}, size={starCounter.Size}, scale={starCounter.Scale}");
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"辉星计数器准备失败: player={player.NetId}, error={exception.Message}");
        }
    }

    /// <summary>按原版场景新建一个辉星计数器（布局取场景默认值，不沿用旧节点的偏移）。</summary>
    private static NStarCounter? CreateStarCounter()
    {
        try
        {
            string path = SceneHelper.GetScenePath("combat/energy_counters/star_counter");
            PackedScene? scene = PreloadManager.Cache.GetScene(path);
            return scene?.Instantiate<NStarCounter>(PackedScene.GenEditState.Disabled);
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"辉星计数器场景实例化失败: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// 把辉星计数器（NStarCounter，储君/Regent 的第二资源）重新绑定到目标玩家。
    /// 原版坑：Initialize 里只有 !_isListeningToCombatState 才会订阅 StarsChanged，
    /// 而这个标志一旦置起就没人复位 → 必须「先退订旧玩家 + 复位标志」再 Initialize，
    /// 否则重绑后辉星再也不会响应 StarsChanged（数值只能靠 _Process 轮询勉强跟上）。
    /// </summary>
    private static void RefreshStarCounterForPlayer(NStarCounter starCounter, Player player)
    {
        try
        {
            if (AccessTools.Field(typeof(NStarCounter), "_player")?.GetValue(starCounter) is Player previous
                && previous.PlayerCombatState != null)
            {
                MethodInfo? onStarsChangedMethod = AccessTools.Method(typeof(NStarCounter), "OnStarsChanged");
                if (onStarsChangedMethod != null)
                {
                    Action<int, int> onStarsChanged = (Action<int, int>)onStarsChangedMethod.CreateDelegate(typeof(Action<int, int>), starCounter);
                    previous.PlayerCombatState.StarsChanged -= onStarsChanged;
                }
            }

            AccessTools.Field(typeof(NStarCounter), "_isListeningToCombatState")?.SetValue(starCounter, false);
            starCounter.Initialize(player);
            AccessTools.Method(typeof(NStarCounter), "RefreshVisibility")?.Invoke(starCounter, Array.Empty<object>());
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"辉星计数器重绑失败: player={player.NetId}, error={exception.Message}");
        }
    }

    private static NStarCounter? TryGetStarCounter(NCombatUi combatUi)
    {
        try
        {
            return AccessTools.Field(typeof(NCombatUi), "_starCounter")?.GetValue(combatUi) as NStarCounter;
        }
        catch
        {
            return null;
        }
    }

    private static ulong? TryGetStarCounterPlayerId(NStarCounter starCounter)
    {
        try
        {
            return (AccessTools.Field(typeof(NStarCounter), "_player")?.GetValue(starCounter) as Player)?.NetId;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取当前能量球绑定的玩家（取不到返回 null，不抛异常）。</summary>
    private static ulong? TryGetCombatEnergyPlayerId(NCombatUi combatUi)
    {
        try
        {
            NEnergyCounter? counter = AccessTools.Field(typeof(NCombatUi), "_energyCounter")?.GetValue(combatUi) as NEnergyCounter;
            if (counter == null)
            {
                return null;
            }

            Player? player = AccessTools.Field(typeof(NEnergyCounter), "_player")?.GetValue(counter) as Player;
            return player?.NetId;
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"读取能量球归属失败: {exception.Message}");
            return null;
        }
    }

    public static void RefreshSharedTopBarForCombat(string source)
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode || !RunManager.Instance.IsInProgress)
        {
            return;
        }

        RunState? runState = RunManager.Instance.DebugOnlyGetState();
        NRun? runNode = NRun.Instance;
        if (runState == null || runNode?.GlobalUi == null)
        {
            return;
        }

        bool potionRefreshed = false;
        bool relicRefreshed = false;

        try
        {
            ulong playerId = Session.CurrentControlledPlayerId ?? LocalContext.NetId ?? LocalSelfCoopContext.PrimaryPlayerId;
            potionRefreshed = NPotionContainerPatch.TryBindPotionContainerToPlayer(runNode.GlobalUi.TopBar.PotionContainer, runState, playerId);
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"战斗前药水栏刷新失败: {exception.Message}");
        }

        try
        {
            relicRefreshed = NRelicInventoryPatch.TryRebuildRelicInventoryToPrimaryPlayer(runNode.GlobalUi.RelicInventory, runState);
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"战斗前遗物栏刷新失败: {exception.Message}");
        }

        if (!potionRefreshed && !relicRefreshed)
        {
            LocalMultiControlLogger.Warn($"战斗前顶部栏刷新未生效: source={source}");
            return;
        }

        AccessTools.Method(typeof(NTopBar), "UpdateNavigation")?.Invoke(runNode.GlobalUi.TopBar, Array.Empty<object>());
        AccessTools.Method(typeof(MegaCrit.Sts2.Core.Nodes.Relics.NRelicInventory), "UpdateNavigation")?.Invoke(runNode.GlobalUi.RelicInventory, Array.Empty<object>());
        LocalMultiControlLogger.Info($"战斗前顶部栏刷新完成: source={source}, potion={potionRefreshed}, relic={relicRefreshed}");
    }

    private static void RefreshTopBarDeck(NTopBarDeckButton deckButton, Player player)
    {
        CardPile? oldPile = AccessTools.Field(typeof(NTopBarDeckButton), "_pile")?.GetValue(deckButton) as CardPile;
        MethodInfo? updateMethod = AccessTools.Method(typeof(NTopBarDeckButton), "OnPileContentsChanged");
        if (oldPile != null && updateMethod != null)
        {
            Action updateHandler = (Action)Delegate.CreateDelegate(typeof(Action), deckButton, updateMethod);
            oldPile.CardAddFinished -= updateHandler;
            oldPile.CardRemoveFinished -= updateHandler;
        }

        deckButton.Initialize(player);
    }

    private static void RefreshDeckViewForControlledPlayer(ulong playerId)
    {
        NDeckViewScreen? deckView = NCapstoneContainer.Instance?.CurrentCapstoneScreen as NDeckViewScreen;
        if (deckView == null)
        {
            return;
        }

        RunState? runState = RunManager.Instance.DebugOnlyGetState();
        Player? player = runState?.GetPlayer(playerId);
        if (runState == null || player == null)
        {
            return;
        }

        try
        {
            CardPile? oldPile = AccessTools.Field(typeof(NDeckViewScreen), "_pile")?.GetValue(deckView) as CardPile;
            MethodInfo? onPileContentsChangedMethod = AccessTools.Method(typeof(NDeckViewScreen), "OnPileContentsChanged");
            if (oldPile != null && onPileContentsChangedMethod != null)
            {
                Action handler = (Action)Delegate.CreateDelegate(typeof(Action), deckView, onPileContentsChangedMethod);
                oldPile.ContentsChanged -= handler;
            }

            CardPile newPile = PileType.Deck.GetPile(player);
            AccessTools.Field(typeof(NDeckViewScreen), "_player")?.SetValue(deckView, player);
            AccessTools.Field(typeof(NDeckViewScreen), "_pile")?.SetValue(deckView, newPile);

            if (onPileContentsChangedMethod != null)
            {
                Action handler = (Action)Delegate.CreateDelegate(typeof(Action), deckView, onPileContentsChangedMethod);
                newPile.ContentsChanged += handler;
                onPileContentsChangedMethod.Invoke(deckView, Array.Empty<object>());
            }
            else
            {
                AccessTools.Method(typeof(NDeckViewScreen), "DisplayCards")?.Invoke(deckView, Array.Empty<object>());
            }

            LocalMultiControlLogger.Info($"卡组界面已切换到当前角色: {playerId}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"刷新卡组界面失败: {exception.Message}");
        }
    }

    private static void RefreshRestSiteForControlledPlayer(ulong playerId)
    {
        NRestSiteRoom? restSiteRoom = NRestSiteRoom.Instance;
        if (restSiteRoom == null)
        {
            return;
        }

        // r479（待查-19 收尾）：原地读档时 `RunManager.Launch` 的 postfix 早于本房重建 ——
        // 旧的 `NRestSiteRoom` 节点还在树里，而新的 `RestSiteSynchronizer` 还没 `BeginRestSite`
        // （`_restSites` 为空）⇒ 下面 `LocalOptionHovered(null)` 按槽位索引空表会抛 IndexOutOfRange。
        // 同步器未就绪就静默跳过，等新房间建好后的就绪回调（`NRestSiteRoomReadyPatch`）再刷新。
        try
        {
            _ = RunManager.Instance.RestSiteSynchronizer.GetLocalOptions();
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Info(
                $"休息区UI刷新跳过（休息区同步器尚未就绪，等新房间就绪回调再处理）: player={playerId}, error={exception.Message}");
            return;
        }

        try
        {
            RunManager.Instance.RestSiteSynchronizer.LocalOptionHovered(null);
            AccessTools.Field(typeof(NRestSiteRoom), "_lastFocused")?.SetValue(restSiteRoom, null);
            AccessTools.Method(typeof(NRestSiteRoom), "UpdateRestSiteOptions")?.Invoke(restSiteRoom, null);
            RestSiteUiRefreshUtil.EnsureChoicesVisibleForLocalPlayer(restSiteRoom, $"runtime-switch-{playerId}");
            LocalMultiControlLogger.Info($"休息区UI已刷新到当前角色: {playerId}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"刷新休息区UI失败: {exception.Message}");
        }
    }

    /// <summary>
    /// 按**席位**在事件同步器里找这一席的事件实例（找不到 = null）。
    ///
    /// 为什么不用 `synchronizer.GetEventForPlayer`：它按 slot 索引 `_playerEvents`，而那个列表只在
    /// `BeginEvent` 里填充；`RunManager.Launch` 的 postfix 早于它（r473 原地读档实机就在这里抛
    /// `ArgumentOutOfRangeException`：新的 EventSynchronizer 还是空的，而 `NEventRoom.Instance`
    /// 仍是旧节点）。按 Owner 找天然容忍"同步器还没准备事件"。
    /// </summary>
    private static EventModel? FindPlayerEvent(EventSynchronizer synchronizer, Player player)
    {
        try
        {
            foreach (EventModel item in synchronizer.Events)
            {
                if (item?.Owner == null)
                {
                    continue;
                }

                if (ReferenceEquals(item.Owner, player))
                {
                    return item;
                }
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"按席位查找事件实例失败（按无事件处理）: {exception.Message}");
        }

        return null;
    }

    private static void RefreshEventRoomForControlledPlayer(ulong playerId)
    {
        if (LocalSelfCoopContext.UseSingleEventFlow)
        {
            return;
        }

        LocalWakuuRelicRuntime.ProbeAndRecoverSelectorStack($"event-refresh-before-{playerId}", allowRecover: true);

        NEventRoom? eventRoom = NEventRoom.Instance;
        EventSynchronizer synchronizer = RunManager.Instance.EventSynchronizer;
        if (eventRoom == null)
        {
            return;
        }

        RunState? runState = RunManager.Instance.DebugOnlyGetState();
        Player? player = runState?.GetPlayer(playerId);
        if (runState == null || player == null)
        {
            return;
        }

        EventModel? targetEvent = FindPlayerEvent(synchronizer, player);

        // r473（原地读档实机）：`RunManager.Launch` 的 postfix **早于** `NGame.LoadRun` 切换场景 ——
        // `SetUpSavedMultiplayer` 已经建好新的 `EventSynchronizer`，但它的 `_playerEvents` 要等
        // `BeginEvent` 才会填充；而此刻 `NEventRoom.Instance` 可能还是**上一次（上一局/读档前的）**节点。
        // 旧实现直接 `GetEventForPlayer` 按 slot 索引空列表 ⇒ `ArgumentOutOfRangeException`（原地读档栽在这）。
        // 找不到本席位的事件实例 ⇒ 说明现在没有可刷新的东西（真正的房间紧接着由 `LoadIntoLatestMapCoord` 建）。
        if (targetEvent == null)
        {
            return;
        }

        // 共享事件默认所有角色共用同一界面；但自定义布局的共享事件（如假商人）把商店库存
        // 绑定在“进房时前台角色”的事件实例上，不按角色重建的话，购买会扣错金币、遗物进错兜。
        // 因此共享事件里只有 Custom 布局需要重建，且仅当当前确实处于事件房间时执行。
        if (synchronizer.IsShared)
        {
            if (targetEvent.LayoutType != EventLayoutType.Custom || runState.CurrentRoom is not EventRoom)
            {
                return;
            }
        }

        EventModel? currentEvent = AccessTools.Field(typeof(NEventRoom), "_event")?.GetValue(eventRoom) as EventModel;
        if (currentEvent == null || currentEvent.Owner == null || currentEvent == targetEvent)
        {
            return;
        }

        try
        {
            ResetEventNodeReference(currentEvent);
            ResetEventNodeReference(targetEvent);

            if (targetEvent.LayoutType == EventLayoutType.Combat && targetEvent.Node == null)
            {
                RunManager.Instance.EventSynchronizer.GenerateInternalCombatStateIfNecessary(targetEvent);
            }

            bool isPreFinished = runState.CurrentRoom is EventRoom currentEventRoom && currentEventRoom.IsPreFinished;
            NEventRoom? refreshedRoom = NEventRoom.Create(targetEvent, runState, isPreFinished);
            if (refreshedRoom == null)
            {
                LocalMultiControlLogger.Warn($"重建事件房间失败：Create 返回 null，player={playerId}");
                return;
            }

            NRun.Instance?.SetCurrentRoom(refreshedRoom);
            LocalWakuuRelicRuntime.ProbeAndRecoverSelectorStack($"event-refresh-after-{playerId}", allowRecover: true);
            string scopeLabel = synchronizer.IsShared ? "共享自定义事件界面" : "非共享事件房间";
            // r147 诊断：事件房间"重建后停在半死状态"（实机 2026-09-25 第一幕，事件末页效果为
            // 牌组选牌时房间推不动）需要区分「弹层没关」还是「事件状态机没走完」——
            // isFinished + 弹层栈快照（inTree=False 即幽灵弹层）足以定性。
            LocalMultiControlLogger.Info(
                $"{scopeLabel}已按当前角色重建: player={playerId}, event={targetEvent.Id.Entry}, "
                + $"isFinished={targetEvent.IsFinished}, overlay={LocalOverlayPhantomGuard.DescribeOverlayStack()}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"切换事件视图失败: {exception.Message}");
        }
    }

    private static void ResetEventNodeReference(EventModel eventModel)
    {
        AccessTools.PropertySetter(typeof(EventModel), nameof(EventModel.Node))
            ?.Invoke(eventModel, new object?[] { null });
    }

    private static void RecordWatchdogScheduleResult(bool scheduled, string reason, ulong playerId, int roundNumber, string source)
    {
        long nowMs = (long)Time.GetTicksMsec();
        // R5-4：窗口状态（懒开窗 / 最近身份 / 成功与被拒计数）在台账里；这里只负责"到点打日志 + 翻滚"。
        RuntimeDiagnosticsLedger.NoteWatchdogSchedule(scheduled, reason, playerId, roundNumber, source, nowMs);
        if (!RuntimeDiagnosticsLedger.IsWatchdogWindowDue(nowMs))
        {
            return;
        }

        LocalWakuuRelicRuntime.SelectorStackSnapshot snapshot = LocalWakuuRelicRuntime.SnapshotSelectorStack();
        LocalMultiControlLogger.Info(
            $"瓦库看门狗调度统计: windowMs={RuntimeDiagnosticsLedger.WatchdogWindowElapsedMs(nowMs)}, scheduled={RuntimeDiagnosticsLedger.WatchdogSuccessCount}, rejected={RuntimeDiagnosticsLedger.DescribeWatchdogRejects()}, lastPlayer={RuntimeDiagnosticsLedger.WatchdogLastPlayerId}, lastRound={RuntimeDiagnosticsLedger.WatchdogLastRound}, lastSource={RuntimeDiagnosticsLedger.WatchdogLastSource}, selectorStackCount={snapshot.Count}, selectorStackTop={snapshot.TopType}");

        RuntimeDiagnosticsLedger.RollWatchdogWindow(nowMs);
    }

    public static void RecordFlowBlockSignal(
        string signal,
        string reason,
        ulong playerId,
        string source,
        int round,
        bool dedupePerRoundPlayer = false)
    {
        if (!LocalSelfCoopContext.IsEnabled)
        {
            return;
        }

        // R5-4：「同一回合同一玩家只记一次」的去重判据收进台账（关闭去重或 round<0 时一律受理）。
        if (!RuntimeDiagnosticsLedger.TryAcceptFlowSignal(signal, round, playerId, dedupePerRoundPlayer))
        {
            return;
        }

        long nowMs = (long)Time.GetTicksMsec();
        RuntimeDiagnosticsLedger.NoteFlowSignal(signal, reason, nowMs);
        if (!RuntimeDiagnosticsLedger.IsFlowWindowDue(nowMs))
        {
            return;
        }

        LocalWakuuRelicRuntime.SelectorStackSnapshot snapshot = LocalWakuuRelicRuntime.SnapshotSelectorStack();
        LocalMultiControlLogger.Warn(
            $"流程阻塞看门狗统计: windowMs={RuntimeDiagnosticsLedger.FlowWindowElapsedMs(nowMs)}, signals={RuntimeDiagnosticsLedger.DescribeFlowSignals()}, player={playerId}, round={round}, source={source}, selectorStackCount={snapshot.Count}, selectorStackTop={snapshot.TopType}");

        RuntimeDiagnosticsLedger.RollFlowWindow(nowMs);
    }

    /// <summary>
    /// 0.113：「敌人已清空（`CombatManager.IsEnding`）、战斗却一直没结算」的**兜底一次**胜利判定。
    ///
    /// 为什么会缺这一次：0.113 的 `ActionExecutor` 在动作执行完后本该 `CheckWinCondition`
    /// （`ActionExecutor.cs:170`），但对
    /// <list type="bullet">
    /// <item><c>EndPlayerTurnAction</c></item>
    /// <item><c>ReadyToBeginEnemyTurnAction</c></item>
    /// </list>
    /// 两类动作**故意跳过**（161-171 行）。本地多控的"全员收口"路径恰好只有这两类动作 ⇒
    /// 最后一个敌人若死在托管/战神就地打出的牌里（不出 `PlayCardAction` 队列），胜利判定永远不会发生，
    /// 表现就是"敌人没了、奖励不出、点结束回合也没用"（2026-11-13 两次实机复现）。
    ///
    /// 安全性：只在 `IsInProgress &amp;&amp; IsEnding`（= 敌人确实清空）时补，且**每场战斗只补一次**
    /// （按 <c>CombatId</c> 记账）—— 避免与原版正常路径叠加导致重复结算发两次奖励。
    /// </summary>
    private static void TryNudgeStalledCombatEnd()
    {
        if (!LocalSelfCoopContext.IsEnabled)
        {
            return;
        }

        CombatManager manager = CombatManager.Instance;
        if (!manager.IsInProgress || !manager.IsEnding)
        {
            return;
        }

        int combatId = manager.CurrentCombatId?.GetHashCode() ?? 0;
        if (_combatEndNudgedCombatId == combatId)
        {
            return;
        }

        long now = (long)Time.GetTicksMsec();
        if (now - _lastCombatEndStallNudgeMs < CombatEndStallNudgeIntervalMs)
        {
            return;
        }

        _lastCombatEndStallNudgeMs = now;
        _combatEndNudgedCombatId = combatId;
        _combatEndNudgeCount++;

        LocalMultiControlLogger.Warn(
            $"检测到敌人已清空但战斗结算未推进，主动补一次胜利判定（0.113 收口路径不做胜利检查）: "
            + $"nudge={_combatEndNudgeCount}, combatId={combatId}");

        _ = manager.CheckWinCondition();
    }

    private static void ReevaluateEndTurnButtonState(NCombatUi combatUi, CombatState combatState, Player currentPlayer)
    {
        if (combatState.CurrentSide != CombatSide.Player)
        {
            return;
        }

        try
        {
            NEndTurnButton button = combatUi.EndTurnButton;
            Player? me = LocalContext.GetMe(combatState);
            bool shouldDisable = CombatManager.Instance.IsPlayerReadyToEndTurn(currentPlayer);
            bool canTakeAction = me != null && me.Creature != null && me.Creature.IsAlive && !shouldDisable;

            AccessTools.PropertySetter(typeof(CombatManager), "PlayerActionsDisabled")?.Invoke(CombatManager.Instance, new object[] { shouldDisable });

            Type? stateType = AccessTools.Inner(typeof(NEndTurnButton), "State");
            FieldInfo? stateField = AccessTools.Field(typeof(NEndTurnButton), "_state");
            MethodInfo? setStateMethod = AccessTools.Method(typeof(NEndTurnButton), "SetState");
            int oldState = -1;
            if (stateField != null && stateField.GetValue(button) != null)
            {
                oldState = Convert.ToInt32(stateField.GetValue(button));
            }

            if (stateType != null && setStateMethod != null)
            {
                object stateValue = Enum.ToObject(stateType, canTakeAction ? 0 : 1);
                setStateMethod.Invoke(button, new object[] { stateValue });
            }

            int newState = -1;
            if (stateField != null && stateField.GetValue(button) != null)
            {
                newState = Convert.ToInt32(stateField.GetValue(button));
            }

            if (canTakeAction && newState == 0)
            {
                TryRepairEndTurnButtonOffscreenPosition(button, stateType != null && oldState != 0);
            }

            button.RefreshEnabled();
            // r104：文字也跟目标玩家对齐（否则切到瓦库后可能仍写着「撤销结束回合」）
            TrySyncEndTurnButtonLabel(button, currentPlayer);

            string handMode = "?";
            try
            {
                handMode = combatUi.Hand.CurrentMode.ToString();
            }
            catch
            {
                // ignore
            }

            LocalMultiControlLogger.Info(
                $"回合结束按钮重评: player={currentPlayer.NetId}, me={me?.NetId.ToString() ?? "null"}, ready={shouldDisable}, actionsDisabled={CombatManager.Instance.PlayerActionsDisabled}, state={oldState}->{newState}, handMode={handMode}, inCardSel={combatUi.Hand.IsInCardSelection}, y={button.Position.Y:0.0}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"刷新回合结束按钮状态失败: {exception.Message}");
        }
    }

    /// <summary>
    /// 对「当前控制角色」重新评估回合结束按钮状态（供回合开始等相位兜底调用）。
    /// 修复：一玩家死亡后，另一存活玩家回合开始时按钮被误判为隐藏/禁用（死亡玩家干扰了
    /// 原版 OnTurnStarted 的 GetMe 判定）。此处按「当前控制角色是否存活且未 ready」强制重评，
    /// 存活玩家回合开始必然能拿到 Enabled 按钮；已结算/非玩家回合则跳过。
    /// </summary>
    public static void ReevaluateEndTurnButtonForControlledPlayer(string source)
    {
        if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress)
        {
            return;
        }

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        if (combatUi == null)
        {
            return;
        }

        CombatState? combatState = TryGetCombatState(combatUi);
        if (combatState == null || combatState.CurrentSide != CombatSide.Player)
        {
            return;
        }

        ulong? controlledId = Session.CurrentControlledPlayerId ?? LocalContext.NetId;
        if (!controlledId.HasValue)
        {
            return;
        }

        Player? player = combatState.GetPlayer(controlledId.Value);
        if (player == null)
        {
            return;
        }

        // 只对「存活且未 ready 可行动」的角色做兜底重评，避免覆盖正常 Ready 状态。
        if (player.Creature == null || !player.Creature.IsAlive || CombatManager.Instance.IsPlayerReadyToEndTurn(player))
        {
            return;
        }

        ReevaluateEndTurnButtonState(combatUi, combatState, player);
        LocalMultiControlLogger.Info($"回合开始兜底重评结束回合按钮: player={player.NetId}, source={source}");
    }

    /// <summary>
    /// 结束回合按钮自愈（r104，BUG-2）：前台角色可操作（存活且未结束回合）时，若按钮仍处于
    /// 禁用/隐藏状态就重评一次。
    ///
    /// 修复「真人先结束回合 → 自动切到瓦库 → 点结束回合无效，切回自己再切到瓦库才生效」：
    /// 按钮状态机绑定前台角色，而自动切人 / 瓦库自动结束回合会绕开原版按钮事件，
    /// 于是按钮可能被留在旧状态（被 <c>Disable()</c> 时点击事件根本不会派发）。
    /// 判定口径见 <see cref="EndTurnButtonReconcilePolicy"/>；只在真需要时动手并节流，
    /// 避免与游戏状态机打架、避免日志刷屏。
    /// </summary>
    public static void ReconcileEndTurnButtonForForeground(string source)
    {
        if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress)
        {
            return;
        }

        // r282：逐帧入口节流（150ms）。下面这段要反射读 `_state`（每帧两次装箱），
        // 真自愈动作本来也有 500ms 节流 —— 判定值不值当不必按 60fps 算。
        long checkMs = (long)Time.GetTicksMsec();
        if (checkMs - _lastEndTurnReconcileCheckMs < EndTurnReconcileCheckIntervalMs)
        {
            return;
        }

        _lastEndTurnReconcileCheckMs = checkMs;

        // 0.113（2026-11-13 实机：战神局"敌人死了但战斗不结束"）：0.113 的 `ActionExecutor` 在执行完
        // `EndPlayerTurnAction` / `ReadyToBeginEnemyTurnAction` 之后**故意跳过** `CheckWinCondition`
        // （`ActionExecutor.cs:161-171`），而本地多控的收口路径恰好只走这两类动作 ⇒
        // 敌人若死在托管/战神就地打出的牌里，就再也没有任何一次胜利判定，`IsEnding` 会一直挂着。
        TryNudgeStalledCombatEnd();

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        if (combatUi == null)
        {
            return;
        }

        CombatState? combatState = TryGetCombatState(combatUi);
        if (combatState == null)
        {
            return;
        }

        ulong playerId = LocalSeatSource.ForegroundSeatId();
        if (playerId == 0UL)
        {
            return;
        }

        Player? player = combatState.GetPlayer(playerId);
        bool foregroundAlive = player?.Creature != null && player.Creature.IsAlive;
        bool foregroundReady = player != null && CombatManager.Instance.IsPlayerReadyToEndTurn(player);

        NEndTurnButton button = combatUi.EndTurnButton;
        if (button == null)
        {
            return;
        }

        // r282：反射句柄解析一次即可（原来每帧 `AccessTools.Field` 一次 + `GetValue` 两次）。
        FieldInfo? stateField = _endTurnButtonStateField
            ??= AccessTools.Field(typeof(NEndTurnButton), "_state");
        bool buttonStateEnabled = stateField?.GetValue(button) != null
            && Convert.ToInt32(stateField.GetValue(button)) == 0;

        if (!EndTurnButtonReconcilePolicy.ShouldReconcile(
                playerSideActive: combatState.CurrentSide == CombatSide.Player,
                combatInProgress: CombatManager.Instance.IsInProgress,
                foregroundAlive: foregroundAlive,
                foregroundReady: foregroundReady,
                inPickFlow: IsCombatUiInPickFlow(),
                buttonStateEnabled: buttonStateEnabled,
                buttonInputEnabled: button.IsEnabled))
        {
            return;
        }

        // 节流：同一场战斗最多 500ms 尝试一次（自愈失败时别每帧硬刷）
        long nowMs = (long)Time.GetTicksMsec();
        if (nowMs - _lastEndTurnReconcileAttemptMs < 500L)
        {
            return;
        }

        _lastEndTurnReconcileAttemptMs = nowMs;

        try
        {
            int stateBefore = stateField?.GetValue(button) != null ? Convert.ToInt32(stateField.GetValue(button)) : -1;
            bool inputBefore = button.IsEnabled;
            ReevaluateEndTurnButtonState(combatUi, combatState, player!);

            if (_endTurnReconcileLogCount < 5)
            {
                _endTurnReconcileLogCount++;
                int stateAfter = stateField?.GetValue(button) != null ? Convert.ToInt32(stateField.GetValue(button)) : -1;
                LocalMultiControlLogger.Info(
                    $"结束回合按钮自愈: player={playerId}, state={stateBefore}->{stateAfter}, " +
                    $"input={inputBefore}->{button.IsEnabled}, source={source}");
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"结束回合按钮自愈失败: {exception.Message}");
        }
    }

    /// <summary>手牌 UI 顺序自愈的逐帧节流（r111）。</summary>
    private const long HandOrderCheckIntervalMs = 250L;

    /// <summary>
    /// 诊断节流：同一处「我们**不处理**的差异」必须持续这么久才记一条 WARN。
    /// 取 1500ms 是因为原版手牌变换的视觉更新**故意延迟约 0.9s**
    /// （<c>NCardTransformShineVfx.PlayUntilCardUpdate</c>：先等 <c>0.75 + 0.125</c> 秒才 <c>UpdateCard</c>），
    /// 那段窗口里「数据已是新牌、UI 还是旧牌」是完全正常的动画态。
    /// </summary>
    private const long HandOrderDiagnosticDelayMs = 1500L;

    private static long _lastHandOrderCheckMs;
    private static string _handOrderDiagSignature = string.Empty;
    private static long _handOrderDiagFirstSeenMs;
    private static string _handOrderDiagLoggedSignature = string.Empty;

    /// <summary>
    /// 手牌 UI 顺序自愈（r111，BUG-7）：把**当前显示的手牌**节点顺序拉回与「前台角色的手牌堆」一致。
    ///
    /// 背景：本地多控下「显示的手牌」只有一份（前台角色的那份），而每个角色各自有一份手牌堆数据。
    /// 手牌变换（<c>CardCmd.Transform</c>）发生在**后台角色**身上时会**故意跳过视觉**（r109，否则原版会到
    /// 前台手牌里找原卡节点并抛 <c>Couldn't get hand node for original card</c>）——若此刻屏幕上显示的正好是
    /// 那个角色的手牌（切人后「延后重建」窗口、或显示层尚未跟上），节点顺序/内容就不会被更新，
    /// 表现为「牌都对但顺序不对，切一次角色（重建手牌 UI）就恢复」。
    ///
    /// 收口为一条不变量：**显示的手牌 UI 顺序必须等于前台角色手牌堆顺序**。判定见
    /// <see cref="HandUiOrderPolicy"/>（纯函数，可单测）；这里只负责安全地落到 Godot 节点：
    /// ① 显示的手牌整个属于别的玩家 → **只记诊断**（重建由切人链路自己负责，这里不抢）；
    /// ② 选牌 / 拖牌 / 出牌 / 有牌等待打出时顺序不可比 → 一律不干预；
    /// ③ 牌是同一批、只是顺序不同 → 按数据顺序重排（**只动次序，不建节点、不删节点**）；
    /// ④ 「**缺节点**」→ r389 起在「手牌空闲 + 差异持续 ≥1.5s + 5s 冷却」时
    /// 走 <see cref="TryRepairMissingHandNodes"/> **单点补建**（只加不删，绝不整表重建）；
    /// 「多余节点」仍然**一律不处理**（清节点 = r112 那条会打断出牌链的动作）。
    /// ⚠ r390：原来的第四条还要求「没有托管出牌作用域在飞」—— 2026-11-22 实测 153 次差异、**补建 0 次**，
    /// 因为缺节点恰恰只发生在别的席位出牌的窗口里 ⇒ 那道闸门把唯一该修的时刻全挡了，已删。
    ///
    /// ⚠ r112：④ 原本会「清多余节点 / 触发整表重建」，实机立刻回归（打出的「数据链」停在屏幕中间不消耗）——
    /// 原版手牌变换的视觉更新是**故意延迟约 0.9s** 的，这段窗口天然「数据新、UI 旧」，
    /// 据此重建会在出牌结算途中把出牌链打断。所以现在**只允许重排**这一种动作。
    /// 逐帧调用点由 <see cref="HandOrderCheckIntervalMs"/> 节流，只在真动手时打 INFO。
    /// </summary>
    public static void ReconcileDisplayedHandOrder(string source)
    {
        if (!LocalSelfCoopContext.IsEnabled || !LocalSelfCoopContext.UseSingleAdventureMode)
        {
            return;
        }

        if (!RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress)
        {
            return;
        }

        NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
        CombatState? combatState = combatUi != null ? TryGetCombatState(combatUi) : null;
        if (combatUi == null || combatState == null)
        {
            return;
        }

        ulong playerId = Session.CurrentControlledPlayerId ?? 0UL;
        Player? player = playerId != 0UL ? combatState.GetPlayer(playerId) : null;
        if (player?.PlayerCombatState == null)
        {
            return;
        }

        NPlayerHand hand = combatUi.Hand;
        if (hand?.CardHolderContainer == null)
        {
            return;
        }

        long nowMs = (long)Time.GetTicksMsec();
        if (nowMs - _lastHandOrderCheckMs < HandOrderCheckIntervalMs)
        {
            return;
        }

        _lastHandOrderCheckMs = nowMs;

        try
        {
            List<NCardHolder> holders = new();
            foreach (Node child in hand.CardHolderContainer.GetChildren())
            {
                if (child is NCardHolder holder && GodotObject.IsInstanceValid(holder) && holder.CardNode?.Model != null)
                {
                    holders.Add(holder);
                }
            }

            // ① 显示的手牌整个属于别的玩家 → 只记诊断：这是切人后「延后重建」窗口的正常中间态，
            //    重建由切人链路自己负责（ApplyControlContext → ScheduleDeferredCombatUiRefresh），
            //    这里再排一次只会在出牌途中整表重建、把出牌链打断（r111 实机回归教训）。
            ulong? displayedOwner = ResolveSingleHandOwner(holders);
            if (displayedOwner.HasValue && displayedOwner.Value != playerId)
            {
                TrackHandOrderDiagnostic(
                    $"stale|{playerId}|{displayedOwner.Value}",
                    "手牌显示归属与前台不一致（仅记录，重建由切人链路负责）: "
                    + $"foreground={playerId}, displayed={displayedOwner.Value}, source={source}");
                return;
            }

            // ② 选牌 / 拖牌 / 出牌流程中 holder 会被搬去别的容器，顺序不可比 → 不干预
            if (hand.InCardPlay || hand.IsInCardSelection || hand.CurrentMode != NPlayerHand.Mode.Play)
            {
                return;
            }

            CardPile handPile = PileType.Hand.GetPile(player);
            List<CardModel> pileCards = handPile.Cards.ToList();

            // ③ 有任何一张手牌堆里的牌，其 holder 不在手牌容器里（拖拽中 / 等待打出 / 已选中）→ 顺序不可比
            foreach (CardModel card in pileCards)
            {
                NCardHolder? existing = hand.GetCardHolder(card);
                if (existing != null && GodotObject.IsInstanceValid(existing)
                    && !hand.CardHolderContainer.IsAncestorOf(existing))
                {
                    return;
                }
            }

            List<string> pileKeys = new(pileCards.Count);
            List<string> pileLabels = new(pileCards.Count);
            foreach (CardModel card in pileCards)
            {
                pileKeys.Add(BuildHandCardKey(card));
                pileLabels.Add(card.Id.Entry);
            }

            List<string> uiKeys = new(holders.Count);
            List<string> uiLabels = new(holders.Count);
            Dictionary<string, NCardHolder> holderByKey = new();
            foreach (NCardHolder holder in holders)
            {
                CardModel model = holder.CardNode!.Model!;
                string key = BuildHandCardKey(model);
                uiKeys.Add(key);
                uiLabels.Add(model.Id.Entry);
                holderByKey[key] = holder;
            }

            HandUiOrderAction action = HandUiOrderPolicy.Decide(pileKeys, uiKeys);
            if (action == HandUiOrderAction.None)
            {
                // 「多余 / 缺失」在变换动画窗口里天然存在，只在持续 ≥1.5s 时记一条诊断；一致时清空诊断状态。
                List<string> extras = HandUiOrderPolicy.ListUiExtras(pileKeys, uiKeys);
                List<string> missing = HandUiOrderPolicy.ListMissingInUi(pileKeys, uiKeys);
                if (extras.Count == 0 && missing.Count == 0)
                {
                    TrackHandOrderDiagnostic(string.Empty, string.Empty);
                }
                else if (extras.Count == 0 && missing.Count > 0 && AllMissingCardsAreMidPlay(pileCards, missing, player))
                {
                    // r406（2026-11-25 实机判读）：缺失的**全是正在打出的牌** = 原版排队的正常窗口
                    // （节点已飞进出牌队列/出牌区，数据要等 `AddDuringManualCardPlay` 才搬走，
                    // 12 席并发时这个窗口实测能到 4 秒）。这不是"手牌不同步"，不记差异 WARN、也不补建
                    // （补了就是"屏幕中间一张 + 手里一张"，r405 用户实机症状）。
                    TrackHandOrderDiagnostic(string.Empty, string.Empty);
                    LogHandMidPlayWindowOnce(player, missing, source);
                }
                else
                {
                    TrackHandOrderDiagnostic(
                        $"gap|{playerId}|{string.Join(",", extras)}|{string.Join(",", missing)}",
                        "手牌UI与数据存在差异: "
                        + $"player={playerId}, 多余=[{string.Join(",", extras.Select(LabelOfKey))}], "
                        + $"缺失=[{string.Join(",", missing.Select(LabelOfKey))}], "
                        + $"数据={pileKeys.Count}张, UI={uiKeys.Count}张, source={source}");

                    // r389/r390：**缺节点**在「手牌空闲 + 差异已持续 1.5s + 5s 冷却」时补建（只加不删）。
                    // 多余节点**仍然一律不动** —— r112 实机：清节点/整表重建会打断出牌结算链。
                    if (missing.Count > 0)
                    {
                        TryRepairMissingHandNodes(combatUi, hand, player, pileCards, missing, source);
                    }
                }

                return;
            }

            // 走到这里只可能是 Reorder：牌是同一批、仅顺序不同 → 只调整节点次序（零节点增删）。
            TrackHandOrderDiagnostic(string.Empty, string.Empty);

            string before = string.Join(",", uiLabels);
            int moved = 0;
            for (int i = 0; i < pileCards.Count; i++)
            {
                if (!holderByKey.TryGetValue(pileKeys[i], out NCardHolder? holder) || !GodotObject.IsInstanceValid(holder))
                {
                    continue;
                }

                if (holder.GetIndex() != i)
                {
                    hand.CardHolderContainer.MoveChildSafely(holder, i);
                    moved++;
                }
            }

            hand.ForceRefreshCardIndices();

            LocalMultiControlLogger.Info(
                $"手牌UI顺序已按数据自愈: player={playerId}, 重排={moved}, "
                + $"前=[{before}], 后=[{string.Join(",", pileLabels)}], source={source}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"手牌UI顺序自愈失败: {exception.Message}");
        }
    }

    private static long _lastCombatUiVisibilityCheckMs;

    private static string _lastCombatUiSignature = string.Empty;

    private const long CombatUiVisibilityCheckIntervalMs = 500L;

    /// <summary>
    /// 战斗 UI 可见性**探针 + 最小自愈**（2026-11-11）。
    ///
    /// <para>实测症状（用户 2026-11-11，`logs-archive\godot__20261111-203138__r345.log`）：瓦库在回合开始自动喝了
    /// 第三方【烟雾弹】（`STS2_AI_A_CARD_POTION_SMOKE_BOMB`）⇒ 原版 `CreatureCmd.Escape` 把该角色移出战斗
    /// （立绘从左侧走出、手牌数据 0 张），随后**手牌 / 抽牌堆 / 弃牌堆 / 结束回合按钮一起消失，且切到哪个角色都不回来**。</para>
    ///
    /// <para>为什么先探针：日志只能证明"数据层已空、前台仍钉在离场角色"（`受控位=角色1` 一直持续），
    /// 但四个 UI 同时消失有两种可能 —— ① 整块 <c>NCombatUi.Visible=false</c>（`Deactivate()` 那一步）；
    /// ② 各子节点被 `AnimOut()` 移到屏幕外。2026-11-11 二次实测给出了答案：**整块/抽牌堆/弃牌堆/结束回合都正常，
    /// 只有 <c>NPlayerHand.Visible=false</c>，而且所有席位的手牌都看不见、新抽的牌也立刻消失**。
    /// 所以自愈两条都保留（整块被隐藏 / 手牌节点被隐藏），其余一律只记录。</para>
    /// </summary>
    public static void ProbeAndHealCombatUiVisibility(string source)
    {
        try
        {
            if (!LocalSelfCoopContext.IsEnabled || !RunManager.Instance.IsInProgress || !CombatManager.Instance.IsInProgress)
            {
                return;
            }

            long nowMs = (long)Time.GetTicksMsec();
            if (nowMs - _lastCombatUiVisibilityCheckMs < CombatUiVisibilityCheckIntervalMs)
            {
                return;
            }

            _lastCombatUiVisibilityCheckMs = nowMs;

            NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
            if (combatUi == null || !GodotObject.IsInstanceValid(combatUi))
            {
                return;
            }

            ulong foreground = LocalSeatSource.ForegroundSeatId();
            CombatState? combatState = TryGetCombatState(combatUi);
            bool uiHidden = !combatUi.Visible;
            bool handHidden = !combatUi.Hand.Visible;

            string Describe()
                => $"整块Visible={combatUi.Visible}, Hand.Visible={combatUi.Hand.Visible}, Hand.Y={combatUi.Hand.Position.Y:F1}, "
                   + $"Hand.Alpha={combatUi.Hand.Modulate.A:F2}, "
                   + $"抽牌堆.Visible={combatUi.DrawPile.Visible}, Y={combatUi.DrawPile.Position.Y:F1}, "
                   + $"弃牌堆.Visible={combatUi.DiscardPile.Visible}, "
                   + $"结束回合.Visible={combatUi.EndTurnButton.Visible}, Y={combatUi.EndTurnButton.Position.Y:F1}, "
                   + $"前台={foreground}, LocalContext.NetId={LocalContext.NetId?.ToString() ?? "null"}";

            // 只在前台角色真的还在战斗里时才动手（离场/死亡的席位没有手牌，显示与否都无意义）。
            Player? foregroundPlayer = foreground == 0UL || combatState == null
                ? null
                : combatState.GetPlayer(foreground);
            bool foregroundInCombat = foregroundPlayer?.Creature != null
                && foregroundPlayer.Creature.IsAlive
                && combatState != null
                && combatState.ContainsCreature(foregroundPlayer.Creature);

            // 自愈只有两条，其余一律只记录：
            // ① 整块被隐藏；② 手牌节点被隐藏（2026-11-11 二次实测：烟雾弹逃跑后**所有玩家**的手牌都看不见，
            //    新抽的牌也立刻消失 ⇒ 是 `NPlayerHand.Visible=false` 且没人恢复，不是残留节点问题）。
            string healedNote = string.Empty;
            if (uiHidden && foreground != 0UL && combatState != null)
            {
                combatUi.Visible = true;
                healedNote += "整块被隐藏 ⇒ 已重新显示; ";
            }

            if (handHidden && foregroundInCombat)
            {
                combatUi.Hand.Visible = true;
                healedNote += "手牌节点被隐藏 ⇒ 已重新显示; ";
            }

            bool healed = healedNote.Length > 0;
            string signature = Describe();
            if (!healed && signature == _lastCombatUiSignature)
            {
                return;
            }

            _lastCombatUiSignature = signature;
            LocalMultiControlLogger.Info(
                $"[战斗UI探针] {signature}{(healed ? ", " + healedNote.TrimEnd() : string.Empty)}, source={source}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"战斗UI可见性探针失败: {exception.Message}");
        }
    }

    /// <summary>手牌变换结束后排一次顺序自愈（下一帧执行，等原版视觉分支先落定）。</summary>
    public static void ScheduleReconcileDisplayedHandOrder(string source)
    {
        try
        {
            Callable.From(() => ReconcileDisplayedHandOrder(source)).CallDeferred();
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"排程手牌UI顺序自愈失败: source={source}, error={exception.Message}");
        }
    }

    /// <summary>手牌比较键：牌名 + 实例标识（同名重复牌如多张防御也能区分）。</summary>
    private static string BuildHandCardKey(CardModel card)
    {
        return $"{card.Id.Entry}#{RuntimeHelpers.GetHashCode(card)}";
    }

    /// <summary>手牌区节点模型若**全部**属于同一个玩家，返回该玩家 id；信息不足（跨玩家/取不到）返回 null。</summary>
    private static ulong? ResolveSingleHandOwner(List<NCardHolder> holders)
    {
        ulong? owner = null;
        foreach (NCardHolder holder in holders)
        {
            ulong? netId = holder.CardNode?.Model?.Owner?.NetId;
            if (netId == null)
            {
                return null;
            }

            if (owner == null)
            {
                owner = netId;
            }
            else if (owner.Value != netId.Value)
            {
                return null;
            }
        }

        return owner;
    }

    /// <summary>把比较键（牌名#实例标识）还原成可读牌名。</summary>
    private static string LabelOfKey(string key)
    {
        int index = key.IndexOf('#');
        return index > 0 ? key.Substring(0, index) : key;
    }

    /// <summary>
    /// 诊断节流（r111/r112）：对「我们**不处理**的差异」只在**同一个差异持续 ≥
    /// <see cref="HandOrderDiagnosticDelayMs"/>** 时记一条 WARN；<paramref name="signature"/> 传空串表示
    /// 当前已一致（重置跟踪状态）。
    ///
    /// 取 1.5s 是因为手牌变换的视觉更新故意延迟约 0.9s（`NCardTransformShineVfx.PlayUntilCardUpdate`），
    /// 那个窗口里「数据是新牌、UI 还是旧牌」属正常，不该报。同一签名只报一次（若之后差异消失又重现，会重新计时）。
    /// </summary>
    private static void TrackHandOrderDiagnostic(string signature, string message)
    {
        if (signature.Length == 0)
        {
            _handOrderDiagSignature = string.Empty;
            _handOrderDiagFirstSeenMs = 0L;
            return;
        }

        long nowMs = (long)Time.GetTicksMsec();
        if (!string.Equals(signature, _handOrderDiagSignature, StringComparison.Ordinal))
        {
            _handOrderDiagSignature = signature;
            _handOrderDiagFirstSeenMs = nowMs;
            return;
        }

        if (nowMs - _handOrderDiagFirstSeenMs < HandOrderDiagnosticDelayMs
            || string.Equals(signature, _handOrderDiagLoggedSignature, StringComparison.Ordinal))
        {
            return;
        }

        _handOrderDiagLoggedSignature = signature;
        LocalMultiControlLogger.Warn(message);
    }

    /// <summary>手牌缺节点补建的尝试时刻（只用于冷却，不参与复位契约：漏清最多多等 5 秒）。</summary>
    private static long _lastHandNodeRepairMs;

    /// <summary>
    /// 手牌 UI「缺节点」的**单点补建**（r389）。
    ///
    /// <para><b>症状</b>（2026-11-21 两局实机，`手牌UI与数据存在差异` 58/50 次，恒为"数据比 UI 多 1 张"）：
    /// 前台角色手牌数据里有这张牌、UI 里没有 holder ⇒ 玩家看不见也点不到那张牌（数据层一直正确，
    /// 瓦库照样能从数据里把它打出去，所以不影响托管、只影响真人）。</para>
    ///
    /// <para><b>成因</b>：<see cref="Patch.CardPileHandVisualOwnerGuardPatch"/> 会在「进手牌那一刻
    /// 归属者不是当前受控席位」时**跳过建节点**（防串手牌）——正常由切人链路整表重建补回来，
    /// 但若那次抽牌发生在**出牌途中/临时切上下文的窗口**里、之后没有发生切人，就没有人来补这一个节点。</para>
    ///
    /// <para><b>为什么只补这一个节点</b>：r112 实机教训 —— 「差异 ⇒ 整表重建」会在出牌结算途中把出牌链
    /// 打断（打出的牌数据卡在屏幕中间不消耗）。所以：只**新增**缺失的 holder，绝不删/重建；
    /// 闸门见 <see cref="HandUiNodeRepairPolicy"/>（手牌空闲 + 差异持续 1.5s + 5s 冷却；r390 已去掉
    /// 「出牌作用域在飞」那道 —— 见策略里的教训）。被挡时打一条 `手牌UI补建闸门: 暂不补, reason=…`。</para>
    ///
    /// <para>走的是原版同一条材料：<c>NCard.Create</c> → 挂到 <c>NCombatRoom.Ui</c> → <c>UpdateVisuals(Hand)</c>
    /// → <c>NPlayerHand.Add(node)</c>（原版进手牌链最后一步就是 <c>handNode?.Add(cardNode)</c>）。</para>
    /// </summary>
    private static void TryRepairMissingHandNodes(
        NCombatUi combatUi,
        NPlayerHand hand,
        Player player,
        IReadOnlyList<CardModel> pileCards,
        IReadOnlyList<string> missingKeys,
        string source)
    {
        try
        {
            if (pileCards.Count == 0 || missingKeys.Count == 0)
            {
                return;
            }

            long nowMs = (long)Time.GetTicksMsec();
            bool handBusy = hand.InCardPlay
                || hand.IsInCardSelection
                || hand.CurrentMode != NPlayerHand.Mode.Play;
            HandUiNodeRepairDecision decision = HandUiNodeRepairPolicy.Evaluate(
                missingKeys.Count,
                handBusy,
                nowMs,
                _handOrderDiagFirstSeenMs,
                _lastHandNodeRepairMs);
            if (decision != HandUiNodeRepairDecision.Repair)
            {
                // r390：被挡也要留证据（同一"原因+席位+缺失清单"只打一条），否则下次还是靠猜
                // —— 2026-11-22 那局 153 次差异、补建 0 次，日志里完全看不出是哪道闸门挡的。
                LogHandNodeRepairBlocked(decision, player, missingKeys, source, nowMs);
                return;
            }

            _lastHandNodeRepairMs = nowMs;
            int repaired = 0;
            int failed = 0;
            int skippedMidPlay = 0;
            foreach (CardModel card in pileCards)
            {
                if (!missingKeys.Contains(BuildHandCardKey(card)))
                {
                    continue;
                }

                try
                {
                    if (hand.GetCardHolder(card) != null)
                    {
                        continue;   // 这段时间里已经被别人补上了
                    }

                    // r405（2026-11-25 用户实机）：桌面上**已经有这张牌的节点**（出牌队列 / 出牌区）
                    // ⇒ 它正在被打出，只是数据还留在手牌堆（原版时序本不会这样，属并发出牌的异常窗口）。
                    // 这时再补一个手牌节点 = **屏幕中间一张 + 手里一张**；而且那张牌会被"变化/消耗/丢弃"
                    // 当成手牌目标（用户实测能让它变化它自己）。所以这里**不补**，只在日志里留证。
                    NCard? existingOnTable = NCard.FindOnTable(card);
                    if (existingOnTable != null && GodotObject.IsInstanceValid(existingOnTable))
                    {
                        skippedMidPlay++;
                        if (LogMidPlayRepairSkipOnce(card))
                        {
                            LocalMultiControlLogger.Info(
                                $"手牌UI补建跳过: 该牌节点已在出牌区/出牌队列（正在打出，数据却还在手牌堆）: "
                                + $"player={player.NetId}, card={card.Id.Entry}, source={source}");
                        }

                        continue;
                    }

                    NCard? node = NCard.Create(card);
                    if (node == null)
                    {
                        failed++;
                        continue;
                    }

                    // 先落在手牌区再入 holder：`NPlayerHand.Add` 会拿节点当前位置当 holder 起点，
                    // 不设的话会从画面左上角（0,0）闪一下再被 RefreshLayout 拉回去。
                    node.Position = hand.GlobalPosition;
                    combatUi.AddChildSafely(node);
                    node.UpdateVisuals(PileType.Hand, CardPreviewMode.Normal);
                    hand.Add(node);
                    repaired++;
                    LocalMultiControlLogger.Info(
                        $"手牌UI单节点补建: player={player.NetId}, card={card.Id.Entry}, source={source}");
                }
                catch (Exception exception)
                {
                    failed++;
                    LocalMultiControlLogger.Warn(
                        $"手牌UI单节点补建失败（该张仍缺失，5s 后再试）: player={player.NetId}, "
                        + $"card={card.Id.Entry}, error={exception.GetType().Name}: {exception.Message}");
                }
            }

            if (repaired > 0)
            {
                // 补上了 ⇒ 下一帧应当一致；把诊断签名清空，让"再出一次差异"能重新计时/重新报。
                _handOrderDiagSignature = string.Empty;
                _handOrderDiagFirstSeenMs = 0L;
                _handOrderDiagLoggedSignature = string.Empty;
                _handNodeRepairBlockedKey = string.Empty;
                LocalMultiControlLogger.Info(
                    $"手牌UI缺节点已补建: player={player.NetId}, 补={repaired}, 失败={failed}, "
                    + $"跳过(出牌中)={skippedMidPlay}, 共缺={missingKeys.Count}, source={source}");
            }
            else if (skippedMidPlay > 0 && LogMidPlayRepairSkipSummaryOnce(player, skippedMidPlay))
            {
                // 全部被 r405 的"该牌正在打出"挡下来：说明这局确实存在「数据留在手牌堆」的窗口，
                // 值得单独一条锚点（下一局判读直接 grep 这句）。
                LocalMultiControlLogger.Info(
                    $"手牌UI补建全部跳过（缺的都是正在打出的牌）: player={player.NetId}, "
                    + $"跳过={skippedMidPlay}, 共缺={missingKeys.Count}, source={source}");
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"手牌UI缺节点补建异常（本次跳过）: {exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>补建闸门"被挡"日志的去重键（只影响日志条数，不参与复位契约）。</summary>
    private static string _handNodeRepairBlockedKey = string.Empty;

    /// <summary>r405：补建被跳过（该牌正在打出）的去重集合，键 = 席位:牌名（每场战斗清一次）。</summary>
    private static readonly HashSet<string> _midPlayRepairSkipLogged = new(StringComparer.Ordinal);

    /// <summary>r405：整批"缺的都是正在打出的牌"摘要的去重键（每场战斗清一次）。</summary>
    private static string _midPlayRepairSkipSummaryKey = string.Empty;

    /// <summary>r405：同一张牌只打一条"补建跳过"（返回 true = 首次，可以打）。</summary>
    private static bool LogMidPlayRepairSkipOnce(CardModel card)
    {
        try
        {
            return _midPlayRepairSkipLogged.Add($"{card.Owner?.NetId}:{card.Id.Entry}");
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>r405：同一席位 + 同一跳过数量的摘要只打一条（返回 true = 首次，可以打）。</summary>
    private static bool LogMidPlayRepairSkipSummaryOnce(Player player, int skipped)
    {
        string key = $"{player.NetId}:{skipped}";
        if (string.Equals(key, _midPlayRepairSkipSummaryKey, StringComparison.Ordinal))
        {
            return false;
        }

        _midPlayRepairSkipSummaryKey = key;
        return true;
    }

    /// <summary>r406："缺的那几张全是正在打出的牌"的日志去重集合（键 = 席位:缺失清单，每场战斗清一次）。</summary>
    private static readonly HashSet<string> _handMidPlayWindowLogged = new(StringComparer.Ordinal);

    /// <summary>
    /// r406：手牌缺的这一批**是否全是"正在打出"的牌**（排队窗口的正常态）。
    /// 只有"全部命中"才算正常 —— 只要有一张是真缺节点，就还得走原来的差异诊断 + 补建。
    /// </summary>
    private static bool AllMissingCardsAreMidPlay(
        IReadOnlyList<CardModel> pileCards,
        IReadOnlyList<string> missingKeys,
        Player player)
    {
        try
        {
            if (pileCards.Count == 0 || missingKeys.Count == 0)
            {
                return false;
            }

            HashSet<string> missing = new(missingKeys, StringComparer.Ordinal);
            bool anyMissing = false;
            foreach (CardModel card in pileCards)
            {
                if (!missing.Contains(BuildHandCardKey(card)))
                {
                    continue;
                }

                anyMissing = true;
                if (!LocalHandSelectionGuard.IsCardMidPlay(card, player.NetId))
                {
                    return false;
                }
            }

            return anyMissing;
        }
        catch (Exception)
        {
            return false;   // 判不出来就按"不是正常窗口"处理（保持原有诊断/补建路径）
        }
    }

    /// <summary>r406：同一席位 + 同一缺失清单只打一条（排队窗口不刷屏）。</summary>
    private static void LogHandMidPlayWindowOnce(
        Player player,
        IReadOnlyList<string> missingKeys,
        string source)
    {
        try
        {
            string key = $"{player.NetId}:{string.Join(",", missingKeys)}";
            if (!_handMidPlayWindowLogged.Add(key))
            {
                return;
            }

            LocalMultiControlLogger.Info(
                $"手牌缺的这一张正在打出（排队窗口，不补建也不记差异）: player={player.NetId}, "
                + $"缺失=[{string.Join(",", missingKeys.Select(LabelOfKey))}], source={source}");
        }
        catch (Exception)
        {
            // 纯日志
        }
    }

    /// <summary>
    /// 记一条「补建被哪道闸门挡住」（r390）。同一个「原因 + 席位 + 缺失清单」只打一次，
    /// 避免每 250ms 一条把日志淹掉；差异变了/原因变了会重新打。
    ///
    /// <para>r392：<see cref="HandUiNodeRepairDecision.PersistPending"/> **不再单独记** —— 那是差异刚出现
    /// 的 1.5 秒正常态（原版手牌变换的视觉更新本就故意延迟约 0.9s）。2026-11-23 实测：一局 192 条闸门日志里
    /// 189 条都是它，纯噪声；真正有价值的只有"手牌忙"和"冷却中"（那两种才说明有人抢/在重试）。</para>
    /// </summary>
    private static void LogHandNodeRepairBlocked(
        HandUiNodeRepairDecision decision,
        Player player,
        IReadOnlyList<string> missingKeys,
        string source,
        long nowMs)
    {
        try
        {
            if (decision == HandUiNodeRepairDecision.PersistPending)
            {
                return;   // 正常态，不记（见上面的 r392 说明）
            }

            string key = $"{decision}|{player.NetId}|{string.Join(",", missingKeys)}";
            if (string.Equals(key, _handNodeRepairBlockedKey, StringComparison.Ordinal))
            {
                return;
            }

            _handNodeRepairBlockedKey = key;
            long persistedMs = _handOrderDiagFirstSeenMs > 0 ? nowMs - _handOrderDiagFirstSeenMs : 0L;
            LocalMultiControlLogger.Info(
                $"手牌UI补建闸门: 暂不补, reason={decision}, player={player.NetId}, "
                + $"缺失=[{string.Join(",", missingKeys.Select(LabelOfKey))}], 已持续={persistedMs}ms, "
                + $"上次尝试={(_lastHandNodeRepairMs > 0 ? _lastHandNodeRepairMs.ToString() : "无")}, source={source}");
        }
        catch (Exception)
        {
            // 纯日志，任何异常都不影响主流程
        }
    }

    /// <summary>
    /// 结束回合按钮点击门禁诊断（r104，BUG-2）：一次性打出「点击为什么没反应」需要的全部条件。
    /// 只在真的点了按钮（走到 <c>CallReleaseLogic</c>）时调用，不会刷屏。
    /// </summary>
    internal static void LogEndTurnButtonClickGate(Player? clickTarget, NEndTurnButton button, string source)
    {
        try
        {
            NCombatUi? combatUi = NCombatRoom.Instance?.Ui;
            string handMode = "?";
            bool inPickFlow = false;
            if (combatUi != null)
            {
                try
                {
                    handMode = combatUi.Hand.CurrentMode.ToString();
                }
                catch
                {
                    // 忽略：诊断用
                }

                inPickFlow = IsCombatUiInPickFlow();
            }

            FieldInfo? stateField = AccessTools.Field(typeof(NEndTurnButton), "_state");
            int state = button != null && stateField?.GetValue(button) != null
                ? Convert.ToInt32(stateField.GetValue(button))
                : -1;

            bool focused = false;
            try
            {
                PropertyInfo? focusedProperty = AccessTools.Property(
                    typeof(MegaCrit.Sts2.Core.Nodes.GodotExtensions.NClickableControl), "IsFocused");
                focused = focusedProperty?.GetValue(button) is bool value && value;
            }
            catch
            {
                // 忽略：诊断用
            }

            Player? foreground = TryGetForegroundPlayer();
            LocalMultiControlLogger.Info(
                $"结束回合点击门禁: target={clickTarget?.NetId.ToString() ?? "null"}, " +
                $"foreground={foreground?.NetId.ToString() ?? "null"}, context={LocalContext.NetId?.ToString() ?? "null"}, " +
                $"state={state}(0=Enabled), inputEnabled={button?.IsEnabled.ToString() ?? "null"}, focused={focused}, " +
                $"handMode={handMode}, inPickFlow={inPickFlow}, source={source}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"结束回合点击门禁诊断失败: {exception.Message}");
        }
    }

    /// <summary>
    /// 让结束回合按钮的文字与**目标玩家**的状态一致（r104）。
    ///
    /// 原版只在 <c>OnTurnStarted</c> / <c>AfterPlayerEndedTurn</c>（且 <c>LocalContext.IsMe(player)</c>）时写按钮文字，
    /// 本地多控下切换前台不走这些事件 → 切到瓦库后按钮可能还写着「撤销结束回合」，
    /// 与按钮此刻的真实行为（结束瓦库回合）不符。这里按目标玩家是否已 ready 同步成
    /// END_TURN / UNDO_END_TURN，视觉与行为对齐。
    /// </summary>
    private static void TrySyncEndTurnButtonLabel(NEndTurnButton button, Player player)
    {
        if (button == null || player?.PlayerCombatState == null)
        {
            return;
        }

        try
        {
            object? label = AccessTools.Field(typeof(NEndTurnButton), "_label")?.GetValue(button);
            if (label == null)
            {
                return;
            }

            bool ready = CombatManager.Instance.IsPlayerReadyToEndTurn(player);
            LocString text = new("gameplay_ui", ready ? "UNDO_END_TURN_BUTTON" : "END_TURN_BUTTON");
            text.Add("turnNumber", player.PlayerCombatState.TurnNumber);
            AccessTools.Method(label.GetType(), "SetTextAutoSize", new[] { typeof(string) })
                ?.Invoke(label, new object[] { text.GetFormattedText() });
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"同步结束回合按钮文字失败: {exception.Message}");
        }
    }

    private static void TryRepairEndTurnButtonOffscreenPosition(NEndTurnButton button, bool forceAnimateIn)
    {
        try
        {
            PropertyInfo? showPosProperty = AccessTools.Property(typeof(NEndTurnButton), "ShowPos");
            PropertyInfo? hidePosProperty = AccessTools.Property(typeof(NEndTurnButton), "HidePos");
            if (showPosProperty == null || hidePosProperty == null)
            {
                return;
            }

            Vector2 showPos = (Vector2)(showPosProperty.GetValue(button) ?? default(Vector2));
            Vector2 hidePos = (Vector2)(hidePosProperty.GetValue(button) ?? default(Vector2));
            if (showPos == default(Vector2) && hidePos == default(Vector2))
            {
                return;
            }

            // 状态已是 Enabled 但节点仍停留在屏幕下方（AnimOut 残留/AnimIn 曾被跳过）时，强制补一次 AnimIn。
            if (forceAnimateIn && button.Position.Y >= hidePos.Y - 2f && button.Position.Y > showPos.Y)
            {
                AccessTools.Method(typeof(NEndTurnButton), "AnimIn")?.Invoke(button, null);
                LocalMultiControlLogger.Info($"回合结束按钮离屏自修复：重新 AnimIn y={button.Position.Y:0.0}");
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"回合结束按钮离屏自修复失败: {exception.Message}");
        }
    }

    private static void EnsureTreasureCursorVisibleAfterSwitch(string source)
    {
        if (!IsTreasurePickingActive())
        {
            return;
        }

        try
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
            Callable.From(delegate
            {
                Input.MouseMode = Input.MouseModeEnum.Visible;
            }).CallDeferred();
            LocalMultiControlLogger.Info($"宝箱切人后已强制恢复鼠标可见: source={source}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"宝箱切人后恢复鼠标失败: source={source}, error={exception.Message}");
        }
    }

    private static bool IsTreasurePickingActive()
    {
        if (!RunManager.Instance.IsInProgress)
        {
            return false;
        }

        TreasureRoomRelicSynchronizer? synchronizer = RunManager.Instance.TreasureRoomRelicSynchronizer;
        if (synchronizer?.CurrentRelics == null || synchronizer.CurrentRelics.Count == 0)
        {
            return false;
        }

        object? votesObject = AccessTools.Field(typeof(TreasureRoomRelicSynchronizer), "_votes")?.GetValue(synchronizer);
        if (votesObject is not System.Collections.IEnumerable votesEnumerable)
        {
            return false;
        }

        foreach (object? vote in votesEnumerable)
        {
            if (vote == null)
            {
                return true;
            }

            bool? voteReceived = AccessTools.Field(vote.GetType(), "voteReceived")?.GetValue(vote) as bool?;
            if (voteReceived == false)
            {
                return true;
            }
        }

        return false;
    }

}

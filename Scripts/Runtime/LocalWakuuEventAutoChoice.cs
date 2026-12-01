using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using LocalMultiControl.Scripts.Patch;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Runs;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 瓦库角色非共享事件自动选择（可行性分析·需求三 b）：
/// 直接操作瓦库玩家自己的 EventModel 实例，逐页按配置策略（first/last/random）选一个可用选项，
/// 与 UI 点击最终执行的 option.Chosen() 同一落点，绕开消息层避免回环双执行。
///
/// 送死保护（复刻原版联机限制，见 NEventOptionButton.OnRelease）：
/// 多人局中点击"当前血量下会死"的选项会被游戏硬拦截（角色弹拒绝气泡），
/// 我们直调 Chosen() 会绕过该拦截，因此这里自行评估
/// option.WillKillPlayer?.Invoke(owner)——为 true 的选项视为禁止项跳过；
/// 若一页全是禁止项则停住交还真人（拍板 #7）。
///
/// 其余中止规则（拍板 #7：复杂事件停住等真人）：
/// - 共享事件一律不碰（EventModel.IsShared / EventSynchronizer.IsShared 投票制）；
/// - 选项触发战斗（EnteringEventCombat 触发）→ 立即停止；
/// - 选择后出现任何弹层（小游戏等，如水晶球）→ 立即停止；
/// - 涅奥（NEOW）默认排除，neowAutoChoose 开关放行；
/// - 水晶球（CRYSTAL_SPHERE）绝对排除。
/// </summary>
internal static class LocalWakuuEventAutoChoice
{
    private const string NeowEventId = "NEOW";
    private const string CrystalSphereEventId = "CRYSTAL_SPHERE";

    /// <summary>首页选项就绪等待上限（毫秒）。</summary>
    private const int OptionsReadyTimeoutMs = 5000;

    /// <summary>
    /// 单个事件选项 <c>Chosen()</c> 的执行超时（BUG-26，r185）。
    /// 取 6 秒：正常选项（含子选牌，由作用域内作答链路即时答完）远快于此；
    /// 要比安全网的 8 秒（<c>LocalWakuuSafetyNet.EventStallTimeoutSec</c>）先到，
    /// 让选择器随 using 干净弹栈、不留残留，安全网接手时是干净现场。
    /// </summary>
    private const int OptionChosenTimeoutMs = 6000;

    /// <summary>正在自动选择的事件归属者（按玩家去重，双瓦库局互不阻塞）。</summary>
    private static readonly HashSet<ulong> _inFlightOwners = new();
    private static readonly object _flightLock = new();

    /// <summary>事件房间当前绑定的 EventModel（`NEventRoom._event`）——判断"房间是否已就位"用，只解析一次。</summary>
    private static readonly System.Reflection.FieldInfo? EventRoomEventField =
        AccessTools.Field(typeof(NEventRoom), "_event");

    /// <summary>random 策略用的独立随机源：不动游戏 RunState RNG，避免污染局内随机序列。</summary>
    private static readonly Random _random = new();
    private static readonly object _randomLock = new();

    /// <summary>
    /// 标记当前是否正在「瓦库事件自动选择」执行事件选项期间（沿异步链流动）。
    /// WakuuEventEnchantAutoAnswerPatch 据此判断：事件选项触发的卡牌选牌（附魔等）
    /// 应自动按策略作答，而不是弹出选牌界面停住等真人。
    /// </summary>
    internal static readonly System.Threading.AsyncLocal<bool> InEventAutoChoiceScope = new System.Threading.AsyncLocal<bool>();

    /// <summary>
    /// 当前「瓦库事件自动选择」正在推进的归属者（沿异步链流动，与 InEventAutoChoiceScope 同步置位）。
    /// RewardsCmdOfferCustomPatch 据此判定：本次奖励是瓦库自动推进事件时触发的，
    /// 即使控制权恰好停在瓦库身上（LocalContext.IsMe=true）也应自动结算——
    /// 否则原版会弹出奖励界面而无人点击，事件选项 await 永久挂起。
    /// </summary>
    internal static readonly System.Threading.AsyncLocal<ulong?> AutoChoiceOwnerId = new System.Threading.AsyncLocal<ulong?>();

    /// <summary>是否正在为该玩家自动推进事件（供事件奖励自动领取判定）。</summary>
    internal static bool IsAutoChoosingFor(Player? player)
    {
        // R3 B2 复核：与奖励自动领取同一类 —— 比的是「事件自动选择作用域是不是这一位的」，
        // 不是席位身份判定 ⇒ 不走席位唯一入口。
        return player != null
               && InEventAutoChoiceScope.Value
               && AutoChoiceOwnerId.Value == player.NetId;
    }

    /// <summary>NEventRoom.RefreshEventState postfix 调用；条件不满足时静默返回。</summary>
    public static void TryBegin(EventModel eventModel)
    {
        try
        {
            if (!LocalSelfCoopContext.IsEnabled
                || !LocalWakuuAutopilotConfig.AutoChooseEvents
                || !RunManager.Instance.IsInProgress
                || RunManager.Instance.EventSynchronizer.IsShared
                || eventModel.Owner == null
                || eventModel.IsFinished
                || eventModel.IsShared
                || !LocalWakuuRelicRuntime.IsVakuuFormMode(eventModel.Owner)
                || !IsEventAllowed(eventModel))
            {
                return;
            }

            // 防重入：Chosen() 会触发 StateChanged → RefreshEventState → 本入口再次被调；
            // 按归属者去重（双瓦库局两个事件可并行各选各的）
            ulong ownerId = eventModel.Owner.NetId;
            lock (_flightLock)
            {
                if (!_inFlightOwners.Add(ownerId))
                {
                    return;
                }
            }

            LocalMultiControlLogger.Info(
                $"瓦库事件自动选择启动: player={ownerId}, event={eventModel.Id.Entry}, strategy={LocalWakuuAutopilotConfig.EventChoiceMode}");
            TaskHelper.RunSafely(RunAsync(eventModel, ownerId));
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"瓦库事件自动选择启动失败: {exception.Message}");
        }
    }

    /// <summary>
    /// 扫描本局所有玩家事件，对满足条件的（瓦库角色、非共享、允许列表）启动自动选择。
    /// 由 EventSynchronizerBeginEventPatch 在进事件房时调用。
    /// </summary>
    public static void TryBeginPendingEvents()
    {
        if (!LocalSelfCoopContext.IsEnabled
            || !LocalWakuuAutopilotConfig.AutoChooseEvents
            || !RunManager.Instance.IsInProgress
            || RunManager.Instance.EventSynchronizer.IsShared)
        {
            return;
        }

        foreach (EventModel candidate in RunManager.Instance.EventSynchronizer.Events)
        {
            TryBegin(candidate);
        }
    }

    private static bool IsEventAllowed(EventModel eventModel)
    {
        string id = eventModel.Id.Entry.ToUpperInvariant();
        if (id == CrystalSphereEventId)
        {
            return false; // 水晶球绝对排除（其完成回调要求 owner==GetMe，软锁高发）
        }

        if (id == NeowEventId && !LocalWakuuAutopilotConfig.NeowAutoChoose)
        {
            return false; // 涅奥默认关（拍板 #3）
        }

        return true;
    }

    private static bool HasSelectableOption(EventModel eventModel)
    {
        return eventModel.CurrentOptions.Any((o) => !o.IsLocked);
    }

    /// <summary>
    /// 复刻原版多人局的送死拦截判定（NEventOptionButton.OnRelease）：
    /// 选项标记了 WillKillPlayer 且对当前归属者评估为 true = 现在选就会死，禁止选择。
    /// </summary>
    private static bool WouldKillOwnerNow(EventModel eventModel, EventOption option)
    {
        if (option.WillKillPlayer == null || eventModel.Owner == null)
        {
            return false;
        }

        try
        {
            return option.WillKillPlayer(eventModel.Owner);
        }
        catch (Exception exception)
        {
            // 判定委托自身异常时保守处理：视作会死，宁可不选
            LocalMultiControlLogger.Warn(
                $"评估事件选项致死条件异常，保守跳过: event={eventModel.Id.Entry}, option={option.TextKey}, error={exception.Message}");
            return true;
        }
    }

    /// <summary>按策略从候选里挑一个：first=第一个 / last=最后一个 / random=随机（逻辑抽为纯函数）。</summary>
    private static EventOption? SelectByStrategy(IReadOnlyList<EventOption> candidates)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        int index;
        lock (_randomLock)
        {
            index = WakuuStrategyPicking.PickIndexByStrategy(
                candidates.Count, LocalWakuuAutopilotConfig.EventChoiceMode, _random);
        }

        return index >= 0 ? candidates[index] : null;
    }

    /// <summary>
    /// 社区统计辅助（可行性分析 §8.2，开关 skadaAssist）：查 SkadaHelper 的事件选项统计，
    /// 按胜率取最优选项；未安装 / 文本未命中 / 样本量不足一律返回 null → 回退既有策略。
    ///
    /// 已知限制（§8.4 风险 2）：第三方按**文本模糊匹配**关联选项，语言敏感——
    /// 中文界面下大概率整体 miss，此处会打出命中率日志供实机核对，miss 时无害降级。
    /// </summary>
    private static EventOption? SelectByCommunityStats(EventModel eventModel, IReadOnlyList<EventOption> candidates)
    {
        if (!LocalWakuuAutopilotConfig.SkadaAssist || eventModel.Owner == null)
        {
            return null;
        }

        if (candidates.Count < 2)
        {
            LogNoChoice(eventModel, candidates, "社区统计");
            return null;
        }

        try
        {
            string characterId = eventModel.Owner.Character.Id.Entry.ToUpperInvariant();
            string eventId = eventModel.Id.Entry.ToUpperInvariant();
            List<WakuuEventSignal>? stats = WakuuSkadaAdapter.TryGetEventSignals(characterId, eventId);
            if (stats == null || stats.Count == 0)
            {
                // 改进-3 诊断：原先只在适配器就绪时打日志，未就绪时静默 → "链没生效"与"没数据"分不清
                LocalMultiControlLogger.Info(
                    $"瓦库事件社区统计无数据（该事件未收录，多为 mod 事件），回退原策略: "
                    + $"event={eventId}, char={characterId}, skadaReady={WakuuSkadaAdapter.IsReady()}");
                return null;
            }

            int[] matched = new int[candidates.Count];
            int hitCount = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                matched[i] = WakuuSignalPicking.MatchEventOptionIndex(GetOptionDisplayText(candidates[i]), stats);
                if (matched[i] >= 0)
                {
                    hitCount++;
                }
            }

            LocalMultiControlLogger.Info(
                $"瓦库事件社区统计匹配: event={eventId}, char={characterId}, 选项={candidates.Count}, 命中={hitCount}");
            if (hitCount == 0)
            {
                return null;
            }

            int bestStatIndex = WakuuSignalPicking.PickBestEventIndex(matched, stats);
            if (bestStatIndex < 0)
            {
                return null; // 命中的条目样本量都不足 → 回退
            }

            int optionIndex = Array.IndexOf(matched, bestStatIndex);
            if (optionIndex < 0)
            {
                return null;
            }

            LocalMultiControlLogger.Info(
                $"瓦库事件按社区统计选取: event={eventId}, index={optionIndex}/{candidates.Count}, "
                + $"winRate={stats[bestStatIndex].WinRate:F3}, count={stats[bestStatIndex].Count}");
            return candidates[optionIndex];
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"瓦库事件社区统计选取失败，回退原策略: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// 选项的本地化显示文本，用于与数据集文本做模糊匹配；取不到返回 null（按未命中处理）。
    /// 与游戏内 NEventOptionButton._Ready 的取文本方式一致。
    /// </summary>
    private static string? GetOptionDisplayText(EventOption option)
    {
        try
        {
            return option.Title?.GetFormattedText();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 个人偏好统计选事件（三级决策链第①级，开关 personalAssist）：
    /// 按选项的稳定 loc key（TextKey）查本机个人记录，口径与卡牌侧一致（改进-3）——
    /// **主信号 = 选择率**（"我遇到这个事件时多选哪个"）+ 因果增益加权，**负面信号出局**；
    /// 无选择率时才退化为按胜率比较。
    /// 任一选项个人样本不足（无倾向）即忽略该选项；全部忽略/全部为负面返回 null → 回退社区统计/既有策略。
    /// 多人局优先参考多人切片（WakuuPersonalQuery.TryGetEventDecisionSignal 内部处理）。
    /// 本链用稳定 loc key 查表，**不受界面语言影响**（社区链是文本模糊匹配）。
    /// </summary>
    private static EventOption? SelectByPersonalStats(EventModel eventModel, IReadOnlyList<EventOption> candidates)
    {
        if (!LocalWakuuAutopilotConfig.PersonalAssist || eventModel.Owner == null)
        {
            return null;
        }

        if (candidates.Count < 2)
        {
            LogNoChoice(eventModel, candidates, "个人统计");
            return null;
        }

        try
        {
            PersonalStore store = LocalPersonalRecorder.Snapshot();
            if (store.eventChoices.Count == 0)
            {
                LocalMultiControlLogger.Info(
                    $"瓦库事件个人统计无记录（记录器还没采到任何事件选项），回退社区/原策略: "
                    + $"event={eventModel.Id.Entry}");
                return null;
            }

            string characterId = eventModel.Owner.Character.Id.Entry.ToUpperInvariant();
            string eventId = eventModel.Id.Entry.ToUpperInvariant();
            bool isMulti = eventModel.Owner.RunState?.Players.Count > 1;

            WakuuEventSignal?[] signals = new WakuuEventSignal?[candidates.Count];
            int withData = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                string optionKey = candidates[i].TextKey;
                if (string.IsNullOrEmpty(optionKey))
                {
                    continue;
                }

                signals[i] = WakuuPersonalQuery.TryGetEventDecisionSignal(
                    store, eventId, optionKey, isMulti, characterId,
                    tierPreference: LocalWakuuAutopilotConfig.PersonalTier);
                if (signals[i] != null)
                {
                    withData++;
                }
            }

            // 改进-3：口径与卡牌 PickBestCardIndex 对齐 —— 选择率为主信号、胜率/因果增益加权、负面信号出局；
            // 决定逻辑抽在纯函数里（WakuuSignalPicking.PickBestEventOptionIndex，可单测）。
            int bestIndex = WakuuSignalPicking.PickBestEventOptionIndex(
                signals, minCount: WakuuPersonalQuery.DefaultMinPersonalCount);
            if (bestIndex >= 0)
            {
                WakuuEventSignal best = signals[bestIndex]!.Value;
                double chosenRate = best.ChosenRate ?? 0.0;
                string gainText = best.WinRateGain.HasValue ? best.WinRateGain.Value.ToString("F3") : "无";
                LocalMultiControlLogger.Info(
                    $"瓦库事件按个人统计选取: event={eventId}, char={characterId}, "
                    + $"index={bestIndex}/{candidates.Count}, option={candidates[bestIndex].TextKey}, "
                    + $"chosenRate={chosenRate:F3}, winRate={best.WinRate:F3}, gain={gainText}, "
                    + $"offered={best.Count}, withData={withData}, tier={LocalWakuuAutopilotConfig.PersonalTier}");
                return candidates[bestIndex];
            }

            if (withData > 0)
            {
                LocalMultiControlLogger.Info(
                    $"瓦库事件个人统计未采用，回退社区/原策略: event={eventId}, 选项={candidates.Count}, "
                    + $"查到个人数据={withData}（样本低于 {WakuuPersonalQuery.DefaultMinPersonalCount} 或全部为负面信号）");
            }
            else
            {
                // 改进-3 诊断：一条日志把「该事件从未被记录」与「记录到了但样本不够」讲清楚。
                // 2026-09-11 实机就是因为这里静默，导致"没生效"与"没数据"无法区分。
                LocalMultiControlLogger.Info(
                    $"瓦库事件个人统计无可用样本，回退社区/原策略: event={eventId}, char={characterId}, "
                    + $"选项={candidates.Count}, 各选项展示次数=[{DescribeOptionSampleCounts(store, eventId, candidates, isMulti, characterId)}], "
                    + $"门槛={WakuuPersonalQuery.DefaultMinPersonalCount}（只计已打完的局）");
            }

            return null;
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"瓦库事件个人统计选取失败，回退原策略: {exception.Message}");
            return null;
        }
    }

    /// <summary>
    /// 改进-3 诊断：本页没有「选择余地」（0/1 个可选）——两条统计链都无从下手。
    /// 单独留痕，避免把这种情况误判成「统计链没生效」。
    /// </summary>
    private static void LogNoChoice(EventModel eventModel, IReadOnlyList<EventOption> candidates, string chain)
    {
        LocalMultiControlLogger.Info(
            $"瓦库事件{chain}跳过（本页仅 {candidates.Count} 个可选，无选择余地），回退原策略: "
            + $"event={eventModel.Id.Entry}");
    }

    /// <summary>
    /// 改进-3 诊断：按首档切片（模式 + 角色）列出各候选的**展示次数**，
    /// 用于区分「该事件从未被记录」与「记录到了但样本低于门槛」。诊断失败不影响决策。
    /// </summary>
    private static string DescribeOptionSampleCounts(
        PersonalStore store,
        string eventId,
        IReadOnlyList<EventOption> candidates,
        bool isMulti,
        string characterId)
    {
        List<string> parts = new(candidates.Count);
        foreach (EventOption candidate in candidates)
        {
            long offered = 0;
            try
            {
                offered = WakuuPersonalQuery
                    .CountEventOptionSlice(
                        store, eventId, candidate.TextKey, isMulti: isMulti, character: characterId)
                    .Offered;
            }
            catch
            {
                // 诊断仅作参考，失败按 0 展示
            }

            string key = string.IsNullOrEmpty(candidate.TextKey) ? "?" : candidate.TextKey;
            parts.Add($"{key}:{offered}");
        }

        return string.Join(", ", parts);
    }

    private static async Task RunAsync(EventModel eventModel, ulong ownerId)
    {
        try
        {
            int page = 0;
            // r420：本地席位的事件必须等**事件房间建好**再自动选。我们的入口挂在
            // EventSynchronizer.BeginEvent 之后，而 NEventRoom.Create 在同一次进入房间的流程里更靠后；
            // 有些原版选项会对 NEventRoom.Instance 做 UI 操作（实证：WATERFALL_OF_OBVIOUS_SECRETS 首页
            // 在 LocalContext.IsMe(Owner) 时 SetPortrait）⇒ 提前执行 = NRE，选项被标记 WasChosen 却推不动页面。
            // 后台席位 IsMe=false，不走那条 UI 分支，所以只有"前台那一个瓦库"会炸。
            bool localOwner = IsLocalEventOwner(eventModel);
            bool roomWaitLogged = false;
            while (RunManager.Instance.IsInProgress && !eventModel.IsFinished)
            {
                // 首页需等待事件模型异步初始化（EventSynchronizer.BeginEvent 内部
                // 对 BeginEvent 是 fire-and-forget，CurrentOptions 稍后才填充）
                if (page == 0)
                {
                    int waitedMs = 0;
                    while (RunManager.Instance.IsInProgress
                           && !eventModel.IsFinished
                           && waitedMs < OptionsReadyTimeoutMs
                           && (!HasSelectableOption(eventModel)
                               || WakuuEventChoiceRecoveryPolicy.ShouldWaitForEventRoom(
                                   localOwner, EventRoomShows(eventModel), eventModel.IsFinished)))
                    {
                        if (!roomWaitLogged && localOwner && !EventRoomShows(eventModel))
                        {
                            roomWaitLogged = true;
                            LocalMultiControlLogger.Info(
                                $"瓦库事件等待事件房间就绪再自动选择（r420 防 NEventRoom.Instance 为 null）: "
                                + $"player={ownerId}, event={eventModel.Id.Entry}");
                        }

                        await Task.Delay(150);
                        waitedMs += 150;
                    }

                    // 等不到房间就不要再往下走：本地席位的选项可能操作 NEventRoom.Instance（见上），
                    // 硬推进会重演 r420 的 NRE（还会把事件按故障收尾掉、白白丢奖励）。这里停住交还真人。
                    if (!eventModel.IsFinished && localOwner && !EventRoomShows(eventModel))
                    {
                        LocalMultiControlLogger.Warn(
                            "瓦库事件等待事件房间就绪超时，放弃自动选择（交还真人）: "
                            + $"player={ownerId}, event={eventModel.Id.Entry}");
                        return;
                    }
                }

                List<EventOption> candidates = eventModel.CurrentOptions
                    .Where((o) => !o.IsLocked && !o.IsProceed)
                    .ToList();
                if (candidates.Count == 0)
                {
                    LocalMultiControlLogger.Info(
                        $"瓦库事件无可自动选择的选项，停住等真人处理: event={eventModel.Id.Entry}, page={page}");
                    return;
                }

                // r420：EventOption.Chosen() 是"先置 WasChosen、再执行效果"⇒ 效果中途抛异常会让这一页的
                // 选项**永久失效**（再选直接空转返回）。这种页面已经无法推进，只能按原版故障口径收尾，
                // 否则本循环会在同一页空转成死循环。
                if (WakuuEventChoiceRecoveryPolicy.IsPagePoisoned(
                        eventModel.IsFinished,
                        candidates.Count,
                        candidates.Count((o) => !o.WasChosen)))
                {
                    LocalMultiControlLogger.Warn(
                        "瓦库事件本页选项都已被标记选择但事件未推进（上一次执行中途抛异常的残留），按原版故障收尾结束事件: "
                        + $"event={eventModel.Id.Entry}, page={page + 1}, options={candidates.Count}");
                    FinishEventAfterFault(eventModel, "poisoned-page");
                    return;
                }

                // 送死保护：剔除"现在选就会死"的选项；若整页都是死路则停住等真人
                List<EventOption> safeCandidates = candidates
                    .Where((o) => !WouldKillOwnerNow(eventModel, o))
                    .ToList();
                if (safeCandidates.Count == 0)
                {
                    LocalMultiControlLogger.Info(
                        $"瓦库事件当前页全部选项都会致死（联机死亡保护），停住等真人处理: "
                        + $"event={eventModel.Id.Entry}, page={page}, options={candidates.Count}");
                    return;
                }

                // 蛇眼判据（2026-12-01 用户口径）：先古之民（Darv）等把遗物做成选项的事件里，
                // 【异蛇之眼】/【异蛇之眼？？？】只在卡组平均费用 > 1.5 时才进入候选
                // （混乱把非 X 费随机成 0~3，期望 1.5；低费卡组拿它纯亏）。判据见 WakuuConfusedRelicPolicy。
                List<EventOption> consideredCandidates = safeCandidates
                    .Where((o) => LocalWakuuConfusedRelicGate.ShouldConsiderEventOption(eventModel.Owner, o))
                    .ToList();
                if (consideredCandidates.Count == 0)
                {
                    LocalMultiControlLogger.Info(
                        $"瓦库事件当前页只剩混乱类遗物选项且卡组太便宜，停住等真人处理: "
                        + $"event={eventModel.Id.Entry}, page={page}, options={safeCandidates.Count}");
                    return;
                }

                safeCandidates = consideredCandidates;

                // 三级决策链：①个人统计（本机偏好）→ ②社区统计（SkadaHelper）→ ③既有策略（first/last/random）。
                EventOption? option = SelectByPersonalStats(eventModel, safeCandidates)
                                      ?? SelectByCommunityStats(eventModel, safeCandidates)
                                      ?? SelectByStrategy(safeCandidates);
                if (option == null)
                {
                    // 理论不可达（三级链对非空候选恒有产出）；万一命中，别再静默退场。
                    LocalMultiControlLogger.Warn(
                        $"瓦库事件决策链没有给出选项，停住等真人处理: event={eventModel.Id.Entry}, page={page + 1}");
                    return;
                }

                bool enteringCombat = false;
                Action combatHandler = () => enteringCombat = true;
                eventModel.EnteringEventCombat += combatHandler;
                try
                {
                    // 事件选项执行期间同时做两件事，缺一不可：
                    // 1) 标记自动选择作用域（InEventAutoChoiceScope）：WakuuEventEnchantAutoAnswerPatch
                    //    据此对已覆盖的 From* 入口（附魔/升级/变化/删除/手牌）按带场景的优先级表作答；
                    // 2) 压入全局策略选择器（与火堆 LocalWakuuRestAutoChoice 同一套已验证做法）：
                    //    兜住所有未逐个拦截的选牌入口——脑蛭「分享知识」走的是
                    //    CardSelectCmd.FromSimpleGridForRewards（从网格里挑一张加入牌组），
                    //    此前不在拦截清单里，会弹出选牌界面把瓦库卡住（r54）。
                    //    压栈期间 CardSelectCmd 任何入口都会先问选择器，不再弹 UI。
                    LocalWakuuStrategySelector selector = new() { LogLabel = "event-option" };

                    // 记录本次选牌归属者（AsyncLocal，仅沿本异步链流动）：
                    // CardSelectCmdSelectorGuardPatch 据此确认"是瓦库在选"从而保留选择器；
                    // 人类选牌（另一条异步链）时该守卫会把选择器临时摘掉，照常弹 UI 给真人。
                    ulong? savedChoicePlayerId = CardSelectForegroundSwitchPatch.CurrentChoicePlayerId.Value;
                    ulong? savedAutoChoiceOwnerId = AutoChoiceOwnerId.Value;
                    using (WakuuSelectorRegistry.Open(ownerId, selector))
                    {
                        CardSelectForegroundSwitchPatch.CurrentChoicePlayerId.Value = ownerId;
                        AutoChoiceOwnerId.Value = ownerId;
                        try
                        {
                            InEventAutoChoiceScope.Value = true;
                            try
                            {
                                // BUG-26 防御（r185）：Chosen() 内部可能走进第三方需要真人配合的子流程
                                //（实证：TouhouAncients「离开梦境」转场在后台席位永久等待）。静默挂死的代价是
                                // 8 秒后安全网只能对着残留选择器收拾现场、且无任何诊断。这里加超时：
                                // 超时 = 放弃本页（选择器随 using 干净弹栈），剩余部分交真人，并点名 option，
                                // 便于下一轮按「逐入口适配」把该子流程补进放行黑名单/作答链。
                                Task chosenTask = option.Chosen();
                                Task finishedTask = await Task.WhenAny(chosenTask, Task.Delay(OptionChosenTimeoutMs));
                                if (finishedTask != chosenTask)
                                {
                                    // 观测被放弃任务的异常，避免 UnobservedTaskException 噪音。
                                    _ = chosenTask.ContinueWith(
                                        (t) => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                                    LocalMultiControlLogger.Warn(
                                        $"瓦库事件选项执行超时（疑似子流程无人应答），停住等真人处理: "
                                        + $"event={eventModel.Id.Entry}, page={page + 1}, option={option.TextKey}, "
                                        + $"timeoutMs={OptionChosenTimeoutMs}");
                                    return;
                                }

                                await chosenTask;
                            }
                            catch (Exception chosenException)
                            {
                                // r420（2026-11-30 实机软锁）：`Chosen()` 的 WasChosen 先于效果执行 ⇒ 效果抛异常后
                                // 这个选项永久失效、页面不推进，真人再点也只会走"空转返回"（实机：点了 4 次没反应）。
                                // 原版 `EventSynchronizer.ChooseOrFinish` 这种情况下会做 FinishAfterFault 让房间出现
                                // Proceed；我们是直调 Chosen()，绕过了那一层，所以必须在这里补同款收尾。
                                if (WakuuEventChoiceRecoveryPolicy.ShouldFinishAfterFault(eventModel.IsFinished, option.WasChosen))
                                {
                                    LocalMultiControlLogger.Warn(
                                        "瓦库事件选项执行抛异常且该选项已被标记选择（不兜底会永久软锁），按原版故障收尾结束事件: "
                                        + $"event={eventModel.Id.Entry}, page={page + 1}, option={option.TextKey}, "
                                        + $"error={DescribeException(chosenException)}");
                                    FinishEventAfterFault(eventModel, "option-threw");
                                    return;
                                }

                                LocalMultiControlLogger.Warn(
                                    "瓦库事件选项执行抛异常，剩余部分交还真人: "
                                    + $"event={eventModel.Id.Entry}, page={page + 1}, option={option.TextKey}, "
                                    + $"error={DescribeException(chosenException)}");
                                return;
                            }
                            finally
                            {
                                InEventAutoChoiceScope.Value = false;
                            }
                        }
                        finally
                        {
                            AutoChoiceOwnerId.Value = savedAutoChoiceOwnerId;
                            CardSelectForegroundSwitchPatch.CurrentChoicePlayerId.Value = savedChoicePlayerId;
                        }
                    }

                    page++;
                    LocalMultiControlLogger.Info(
                        $"瓦库事件已自动选择: event={eventModel.Id.Entry}, page={page}, "
                        + $"strategy={LocalWakuuAutopilotConfig.EventChoiceMode}, option={option.TextKey}");
                }
                finally
                {
                    eventModel.EnteringEventCombat -= combatHandler;
                }

                if (enteringCombat)
                {
                    LocalMultiControlLogger.Info(
                        $"瓦库事件选项触发战斗，停止自动选择: event={eventModel.Id.Entry}");
                    return;
                }

                if (eventModel.IsFinished)
                {
                    break; // 事件已结束：残留的奖励界面由既有"事件流程已完成"链路收尾，无需在此停住
                }

                // 小游戏/其它自定义弹层出现即停（水晶球类事件的兜底）。
                // 注：事件卡牌奖励已由 RewardsCmdOfferCustomPatch 在事件自动选择作用域内自动结算，
                // 走不到这里；这里再留下弹层类型日志，便于遇到新的自定义弹层时快速定位。
                if (NOverlayStack.Instance?.ScreenCount > 0)
                {
                    LocalMultiControlLogger.Info(
                        $"瓦库事件选择后出现弹层，停住等真人处理: event={eventModel.Id.Entry}, "
                        + $"screenCount={NOverlayStack.Instance.ScreenCount}, "
                        + $"top={NOverlayStack.Instance.Peek()?.GetType().Name ?? "none"}");
                    return;
                }

                await Task.Delay(250);
            }

            LocalMultiControlLogger.Info($"瓦库事件自动选择完成: event={eventModel.Id.Entry}, pages={page}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                "瓦库事件自动选择异常，剩余部分交还真人: "
                + $"event={eventModel.Id.Entry}, error={DescribeException(exception)}");
        }
        finally
        {
            lock (_flightLock)
            {
                _inFlightOwners.Remove(ownerId);
            }
        }
    }

    /// <summary>
    /// 本事件是否归**本地（前台）席位**。只有这种席位的事件房间会被真正创建，原版选项也可能对它做 UI 操作。
    /// 判定失败一律按"后台席位"处理：宁可不等，也不要把后台事件卡在等待里（后台根本没有房间可等）。
    /// </summary>
    private static bool IsLocalEventOwner(EventModel eventModel)
    {
        try
        {
            return eventModel.Owner != null && LocalContext.IsMe(eventModel.Owner);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>当前事件房间显示的是不是这个事件（= 房间已就位，`NEventRoom.Instance` 不再为 null）。</summary>
    private static bool EventRoomShows(EventModel eventModel)
    {
        try
        {
            NEventRoom? room = NEventRoom.Instance;
            if (room == null || EventRoomEventField == null)
            {
                return false;
            }

            return ReferenceEquals(EventRoomEventField.GetValue(room) as EventModel, eventModel);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 按原版 `EventSynchronizer.ChooseOrFinish` 的故障口径收尾：让房间出现 Proceed，避免整局卡死。
    /// 这会把事件标记为已完成（该事件的奖励拿不到），但比"永久软锁、只能退局"好——原版遇到同样的异常也是这么做的。
    /// </summary>
    private static void FinishEventAfterFault(EventModel eventModel, string source)
    {
        try
        {
            // 0.114 起原版提供 EventModel.FinishAfterFault()；0.111 没有，只有 protected
            // SetEventFinished(LocString)（内部 = SetEventState(desc, 空) + IsFinished + EnsureCleanup）。
            // 双版本共用同一份源码 ⇒ 按"有就用、没有就反射调 SetEventFinished"处理。
            System.Reflection.MethodInfo? finishAfterFault = AccessTools.Method(typeof(EventModel), "FinishAfterFault");
            if (finishAfterFault != null)
            {
                finishAfterFault.Invoke(eventModel, null);
            }
            else
            {
                System.Reflection.MethodInfo? setFinished = AccessTools.Method(
                    typeof(EventModel),
                    "SetEventFinished",
                    new[] { typeof(MegaCrit.Sts2.Core.Localization.LocString) });
                if (setFinished == null)
                {
                    LocalMultiControlLogger.Warn(
                        "瓦库事件故障收尾不可用（找不到 FinishAfterFault / SetEventFinished）: "
                        + $"event={eventModel.Id.Entry}");
                    return;
                }

                // 传当前描述（可能为 null，原版 SetEventState 允许）——只要求把选项清空并标记结束。
                setFinished.Invoke(eventModel, new object?[] { eventModel.Description });
            }

            LocalMultiControlLogger.Warn(
                $"瓦库事件已按故障收尾结束（房间将出现 Proceed）: event={eventModel.Id.Entry}, "
                + $"source={source}, isFinished={eventModel.IsFinished}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn(
                $"瓦库事件故障收尾失败: event={eventModel.Id.Entry}, source={source}, error={DescribeException(exception)}");
        }
    }

    /// <summary>
    /// 异常摘要 = 类型 + 消息 + 栈顶 4 帧。
    /// ⚠ 只打 Message（旧做法）在 "Object reference not set to an instance of an object." 这类异常上等于没信息
    /// —— 2026-11-30 这次软锁就是因为没有栈，只能靠反编译原版事件才定到 `NEventRoom.Instance` 为 null。
    /// </summary>
    private static string DescribeException(Exception exception)
    {
        try
        {
            System.Text.StringBuilder builder = new();
            builder.Append(exception.GetType().Name).Append(": ").Append(exception.Message);
            using System.IO.StringReader reader = new(exception.ToString());
            int frames = 0;
            string? line;
            while (frames < 4 && (line = reader.ReadLine()) != null)
            {
                string trimmed = line.Trim();
                if (!trimmed.StartsWith("at ", StringComparison.Ordinal))
                {
                    continue;
                }

                builder.Append(" | ").Append(trimmed);
                frames++;
            }

            return builder.ToString();
        }
        catch
        {
            return $"{exception.GetType().Name}: {exception.Message}";
        }
    }
}

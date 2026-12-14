using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LocalMultiControl.Scripts.Models.Relics;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「原地读档」（P3 局内 SL，2026-12-14 r473 第一版）：在**局内**把这一局拆掉再读回同一份存档，
/// 不经过主菜单。
///
/// 与既有「重开本房」的关系：那条链路是 `回主菜单（ReturnToMainMenu → CleanUp）` +
/// `LocalQuickRestartLoader.TryLoadDirectlyAsync()`，**结果一样**（回到最近存档点 = 本房入口），
/// 只是多一趟主菜单往返。本类把中间那趟省掉：`FadeOut → RunManager.CleanUp() → 重建回环会话 + 大厅 → LoadRun`。
///
/// ⚠ 危险动作是 `RunManager.CleanUp()`（释放同步器、断网络、清弹层/战斗、`State = null`）——
/// 所以顺序必须是「先把存档读好并校验 → 再拆局」，拆局后一口气重建；任何一步失败都**交回旧链路**
/// （调用方会 `ReturnToMainMenu` + 快速读档），绝不停在半销毁状态。
///
/// ⚠ 存档点限制：游戏没有手动存档，自动存档只有三处（进节点前 / 战斗胜利后 / 事件全部结束）
/// ⇒ 读档回到的是**最近那个存档点**，不是"当前帧"。
/// </summary>
internal static class LocalInPlaceSaveLoader
{
    /// <summary>等自动存档写盘的上限（超时就放弃原地版，交回旧链路；旧链路自己也会等）。</summary>
    private const int SaveWriteTimeoutMs = 10_000;

    /// <summary>
    /// 尝试原地读档。返回 true = 已经读回本局；false = **没有（或没能）完成**，调用方应走旧链路。
    /// 本方法保证：返回 false 时若已拆局，会话处于关闭态（调用方的旧链路会自己重开）。
    /// </summary>
    public static async Task<bool> TryReloadInPlaceAsync()
    {
        const string Source = "inplace-sl";
        bool tornDown = false;
        try
        {
            // —— 阶段 0：前置判据（任何一条不成立 ⇒ 直接交回旧链路，此时**还没拆局**）
            RunManager runManager = RunManager.Instance;
            bool sessionEnabled = LocalSelfCoopContext.IsEnabled;
            bool runInProgress = runManager.IsInProgress;
            bool isClient = runManager.NetService?.Type == NetGameType.Client;
            bool envDisabled = InPlaceReloadPolicy.IsDisabledByEnvironment(
                Environment.GetEnvironmentVariable(InPlaceReloadPolicy.EnvVarName));

            if (!InPlaceReloadPolicy.ShouldAttempt(
                    sessionEnabled, runInProgress, isClient, envDisabled, out string skipReason))
            {
                LocalMultiControlLogger.Info($"原地读档不适用，交回旧链路: reason={skipReason}");
                return false;
            }

            // —— 阶段 1：存档侧校验（写盘完成 → 读 tag → 读存档 → 是不是本场本地队伍）
            if (!await WaitForSaveWriteAsync(Source))
            {
                return false;
            }

            if (!LocalSelfCoopSaveTag.TryReadCurrentProfile(out List<ulong> playerIds, out List<ulong> wakuuPlayerIds)
                || playerIds.Count < 2)
            {
                LocalMultiControlLogger.Warn("原地读档放弃：未找到有效本地多控玩家标记。");
                return false;
            }

            ulong primaryPlayerId = playerIds[0];
            ReadSaveResult<SerializableRun> readSaveResult =
                SaveManager.Instance.LoadAndCanonicalizeMultiplayerRunSave(primaryPlayerId);
            if (!readSaveResult.Success || readSaveResult.SaveData == null)
            {
                LocalMultiControlLogger.Warn("原地读档放弃：多人存档读取失败。");
                return false;
            }

            SerializableRun saveData = readSaveResult.SaveData;
            if (!LocalSelfCoopContext.IsSaveOwnedByLocalSelfCoop(saveData))
            {
                LocalMultiControlLogger.Warn("原地读档放弃：存档玩家与本地多控标记不一致。");
                return false;
            }

            NGame? game = NGame.Instance;
            if (game == null)
            {
                LocalMultiControlLogger.Warn("原地读档放弃：NGame.Instance 为空。");
                return false;
            }

            LogSnapshot(Source, runManager, saveData);
            // r475：四权之神计数 / 分身登记 / 临时席位的拆局前现场（回归 P1 的判读锚点）。
            LogCarryOverState("拆局前");
            // —— 阶段 2：黑幕 → 拆局 → 一口气重建（中间不能有 await 之外的长空档，守卫 0.5s 轮询）
            await game.Transition.FadeOut();
            tornDown = true;
            runManager.CleanUp();
            LocalMultiControlLogger.Info($"原地读档：已就地清理本局（未经主菜单），开始重建回环会话。 source={Source}");

            // CleanUp 的 Postfix（OnRunCleanup）会关读档窗口、复位会话状态 ⇒ 这里必须重新锚定席位快照。
            LocalSelfCoopContext.OpenLoadReplayWindow(Source);
            LocalSelfCoopContext.UseSavedPlayerIds(playerIds);
            LocalSelfCoopContext.UseSavedWakuuPlayerIds(wakuuPlayerIds);

            // 已经黑屏过了 ⇒ playFadeOut:false，避免二次淡出多等 0.8 秒。
            bool entered = await LocalQuickRestartLoader.EnterLoadedRunAsync(
                saveData, primaryPlayerId, Source, playFadeOut: false);
            if (!entered)
            {
                LocalMultiControlLogger.Warn("原地读档：进局链路返回失败，交回旧链路。");
                return false;
            }

            LocalMultiControlLogger.Info($"原地读档完成: source={Source}, players={playerIds.Count}, wakuu={wakuuPlayerIds.Count}");
            // r475：读档后的现场 —— 计数应回到存档点的值，分身登记 / 临时席位应为 0（回归 P1 证据）。
            LogCarryOverState("读档后");
            return true;
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Error($"原地读档失败（tornDown={tornDown}），交回旧链路: {exception}");
            // 已拆局时把会话收干净，交给调用方的旧链路（它会自己 Enable / 读档），不会停在半销毁状态。
            try
            {
                LocalSelfCoopContext.Disable("inplace-sl-failed");
            }
            catch
            {
                // 会话复位本身失败也不该再冒泡：调用方仍会走旧链路。
            }

            return false;
        }
    }

    /// <summary>
    /// 等自动存档写盘完成（`SaveManager.CurrentRunSaveTask`）。超时返回 false（放弃原地版）。
    /// 为什么要等：原版三处自动存档是 fire-and-forget，紧接着读档可能读到写了一半的文件。
    /// </summary>
    private static async Task<bool> WaitForSaveWriteAsync(string source)
    {
        Task? pending = SaveManager.Instance.CurrentRunSaveTask;
        if (pending == null)
        {
            LocalMultiControlLogger.Info($"原地读档：当前没有在写的存档，直接读最近一次落盘。 source={source}");
            return true;
        }

        LocalMultiControlLogger.Info($"原地读档：自动存档正在写盘，等它完成再读（上限 {SaveWriteTimeoutMs}ms）。 source={source}");
        Task finished = await Task.WhenAny(pending, Task.Delay(SaveWriteTimeoutMs));
        if (!ReferenceEquals(finished, pending))
        {
            LocalMultiControlLogger.Warn(
                $"原地读档放弃：等写盘超过 {SaveWriteTimeoutMs}ms 仍未完成（交回旧链路，那边会自己等）。");
            return false;
        }

        try
        {
            await pending;
        }
        catch (Exception exception)
        {
            // 写盘自己失败 ⇒ 读到的只会是上一份存档；记录下来，但仍然继续（等同旧链路的行为）。
            LocalMultiControlLogger.Warn($"原地读档：等待的存档任务抛异常（继续读上一份落盘）: {exception.Message}");
        }

        LocalMultiControlLogger.Info($"原地读档：写盘已完成。 source={source}");
        return true;
    }

    /// <summary>
    /// 四权之神计数 / 分身登记 / 临时席位的现场（r475，回归 P1 的判读锚点）。
    ///
    /// 读档会重放整局 ⇒ 要能一眼看出"计数是不是回到存档点的值""分身 / 战神席位有没有残留"：
    /// <list type="bullet">
    /// <item>拆局前：这些**本就存在**（计数 ≥1、可能还有在册分身）；</item>
    /// <item>读档后：计数 = 存档点的值（≤ 拆局前），分身登记与临时席位必须是 <c>0</c>。</item>
    /// </list>
    /// </summary>
    private static void LogCarryOverState(string phase)
    {
        try
        {
            RunState? runState = RunManager.Instance.DebugOnlyGetState();
            List<string> relicParts = new();
            if (runState != null)
            {
                foreach (Player player in runState.Players)
                {
                    LocalWakuuFourElementsRelic? relic =
                        player.Relics.OfType<LocalWakuuFourElementsRelic>().FirstOrDefault();
                    if (relic != null)
                    {
                        relicParts.Add($"{player.NetId}:charges={relic.Charges}/shares={relic.AttributeShares}");
                    }
                }
            }

            LocalMultiControlLogger.Info(
                $"原地读档：{phase}现场快照: 四权之神=[{string.Join(",", relicParts)}], "
                + $"分身登记={FourElementsCloneFactory.SpawnedClones.Count}, "
                + $"临时席位={LocalSelfCoopContext.TemporarySeatIds.Count}, "
                + $"局内玩家={runState?.Players.Count}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"原地读档：{phase}现场快照记录失败（不影响流程）: {exception.Message}");
        }
    }

    /// <summary>
    /// 拆局前的现场快照锚点：实机判读"回滚到哪个存档点"只看这一条（幕 / 楼层 / 席位 / 存档房间 / 网络类型）。
    /// </summary>
    private static void LogSnapshot(string source, RunManager runManager, SerializableRun saveData)
    {
        try
        {
            string netType = runManager.NetService?.Type.ToString() ?? "none";
            LocalMultiControlLogger.Info(
                $"原地读档：准备拆局重读（本局快照）: source={source}, act={saveData.CurrentActIndex + 1}, "
                + $"floor={saveData.FloorReached}, players={saveData.Players.Count}, numReloads={saveData.NumReloads}, "
                + $"preFinishedRoom={saveData.PreFinishedRoom?.RoomType.ToString() ?? "none"}, netType={netType}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"原地读档：现场快照记录失败（不影响流程）: {exception.Message}");
        }
    }
}

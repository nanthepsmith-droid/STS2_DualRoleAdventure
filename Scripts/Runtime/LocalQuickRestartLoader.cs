using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace LocalMultiControl.Scripts.Runtime;

internal static class LocalQuickRestartLoader
{
    public static async Task<bool> TryLoadDirectlyAsync()
    {
        try
        {
            if (!LocalSelfCoopSaveTag.TryReadCurrentProfile(out List<ulong> playerIds, out List<ulong> wakuuPlayerIds)
                || playerIds.Count < 2)
            {
                LocalMultiControlLogger.Warn("快速重启失败：未找到有效本地多控玩家标记。");
                return false;
            }

            ulong primaryPlayerId = playerIds[0];
            // r167（BUG-22）：快速重启同样是读档流程，窗口内守卫不得清会话（否则瓦库停摆、奖励归属软锁）。
            LocalSelfCoopContext.OpenLoadReplayWindow("quick-restart");
            LocalSelfCoopContext.UseSavedPlayerIds(playerIds);
            // r166 修（BUG-22）：ESC 快速重启读档同样要恢复瓦库席位（否则重启后瓦库不出牌/不选事件）。
            LocalSelfCoopContext.UseSavedWakuuPlayerIds(wakuuPlayerIds);
            LocalMultiControlLogger.Info($"快速重启已恢复瓦库席位: {string.Join(",", wakuuPlayerIds)}");

            ReadSaveResult<SerializableRun> readSaveResult = SaveManager.Instance.LoadAndCanonicalizeMultiplayerRunSave(primaryPlayerId);
            if (!readSaveResult.Success || readSaveResult.SaveData == null)
            {
                LocalMultiControlLogger.Warn("快速重启失败：多人存档读取失败。");
                return false;
            }

            SerializableRun saveData = readSaveResult.SaveData;
            if (!LocalSelfCoopContext.IsSaveOwnedByLocalSelfCoop(saveData))
            {
                LocalSelfCoopSaveTag.ClearCurrentProfile();
                LocalMultiControlLogger.Warn("快速重启失败：存档玩家与本地多控标记不一致。");
                return false;
            }

            return await EnterLoadedRunAsync(saveData, primaryPlayerId, "quick-restart", playFadeOut: true);
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Error($"ESC 快速重启直接读档失败: {exception}");
            return false;
        }
    }

    /// <summary>
    /// 用**已经读好的存档**建局域网回环会话并进局（「回主菜单读档」与「原地读档」共用同一条链路）。
    ///
    /// 调用约定（两条链路都一样）：
    /// 1. 读档窗口已开（`OpenLoadReplayWindow`）、席位快照已恢复（`UseSavedPlayerIds` / `UseSavedWakuuPlayerIds`）；
    /// 2. `RunManager.State == null`（原版 `SetUpSavedMultiplayer` 会在 State 非空时直接抛）；
    /// 3. 没有遗留的读档界面（本方法自己建 `LoadRunLobby`，不经过界面）。
    /// </summary>
    /// <param name="playFadeOut">
    /// 自己播转场黑幕。原地读档在拆局之前已经 `FadeOut` 过，这里传 false（否则会二次淡出、多等 0.8 秒）。
    /// </param>
    internal static async Task<bool> EnterLoadedRunAsync(
        SerializableRun saveData,
        ulong primaryPlayerId,
        string source,
        bool playFadeOut)
    {
        LocalLoopbackHostGameService netService = new LocalLoopbackHostGameService(primaryPlayerId);
        LocalSelfCoopContext.Enable(netService);

        LoadRunLobby lobby = new LoadRunLobby(netService, NoopLoadRunLobbyListener.Instance, saveData);
        lobby.AddLocalHostPlayer();

        NGame game = NGame.Instance ?? throw new InvalidOperationException("NGame.Instance is null.");
        game.RemoteCursorContainer.Initialize(lobby.InputSynchronizer, lobby.PlayerIds);
        game.ReactionContainer.InitializeNetworking(netService);

        // R3 B5 复核：按主席位 id 在存档里**查人**（lookup 型两两比较），不是身份判定 ⇒ 不走 `LocalSeatSource`。
        if (playFadeOut)
        {
            SerializablePlayer localPlayer = saveData.Players.First((player) => player.NetId == primaryPlayerId);
            if (localPlayer.CharacterId != null)
            {
                CharacterModel transitionCharacter = ModelDb.GetById<CharacterModel>(localPlayer.CharacterId);
                SfxCmd.Play(transitionCharacter.CharacterTransitionSfx);
                await game.Transition.FadeOut(0.8f, transitionCharacter.CharacterSelectTransitionPath);
            }
            else
            {
                await game.Transition.FadeOut();
            }
        }

        // r473（实机：重开本房后还响主菜单 BGM）：菜单音乐是 `NAudioManager` 独立播的，
        // 原版每个"离开主菜单"的入口（继续游戏 / 角色选择 / 每日 / 自定义 …）都会自己 `StopMusic()`；
        // 我们直接建大厅读档、绕过那些界面 ⇒ 必须自己停，否则菜单曲会一直压在本局之上。
        NAudioManager.Instance?.StopMusic();

        RunState runState = RunState.FromSerializable(saveData);
        await RunManager.Instance.SetUpSavedMultiplayer(runState, lobby);
        await game.LoadRun(runState, saveData.PreFinishedRoom);
        lobby.CleanUp(disconnectSession: false);
        await game.Transition.FadeIn();
        LocalMultiControlLogger.Info($"{source}: 已直接完成读档并进入游戏。");
        return true;
    }

    internal sealed class NoopLoadRunLobbyListener : ILoadRunLobbyListener
    {
        internal static readonly NoopLoadRunLobbyListener Instance = new NoopLoadRunLobbyListener();

        public void PlayerConnected(LoadRunLobbyPlayer player)
        {
        }

        public void RemotePlayerDisconnected(ulong playerId)
        {
        }

        public Task<bool> ShouldAllowRunToBegin()
        {
            return Task.FromResult(true);
        }

        public void BeginRun()
        {
        }

        public void PlayerReadyChanged(ulong playerId)
        {
        }

        public void LocalPlayerDisconnected(NetErrorInfo info)
        {
        }
    }
}

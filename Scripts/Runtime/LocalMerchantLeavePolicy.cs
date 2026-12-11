#nullable enable

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 「离开商店」这条链路的本地多控口径（游戏 0.115 起必须处理）。
///
/// <para><b>0.115 改了什么</b>：<c>RunManager.ExitRoom</c> 新增
/// <c>await State.CurrentRoom.BeforeExit(State)</c>；<c>MerchantRoom.BeforeExit</c> 会
/// <c>MerchantSynchronizer.BeforeLocalMerchantExited()</c> 然后 <c>await WaitForAllPlayersLeaving()</c>。
/// 而 <c>SetupInventories</c> 给**每个** <c>RunState.Players</c> 建一个 <c>TaskCompletionSource</c>，
/// 只有"不在大厅里"的玩家才立刻置完成。</para>
///
/// <para><b>为什么本地多控必崩</b>：我们 2~12 个席位都是本地回环里的**真实大厅玩家**
/// （`_runLobby.PlayerIds` 里都有）⇒ 除自己以外没有任何人会发
/// <c>ExitingMerchantRoomMessage</c> ⇒ <c>WaitForAllPlayersLeaving</c> 永远等不到
/// ⇒ <c>MoveToMapCoordAction</c> 卡在 <c>began executing</c> ⇒ 画面停在转场黑幕，
/// 而挂在更高 CanvasLayer 上的注入 UI（选人箭头等）照样可见、可点。实测症状：
/// 离开商店后选下一个节点（精英）时全屏黑，只有我方 UI 还在。</para>
///
/// <para><b>口径</b>：本地多控下所有席位同机，离店天然"全员瞬间离场"，**跳过等待**。
/// 仍然保留 <c>BeforeLocalMerchantExited()</c> 的前半段（置 `_isLocalPlayerLeaving`、发离店消息），
/// 所以"离店后拒绝购买"这条原版语义不变。</para>
/// </summary>
internal static class LocalMerchantLeavePolicy
{
    /// <summary>本地多控（同机多席位）时是否跳过「等全员离店」。</summary>
    internal static bool ShouldSkipWaitingForEveryPlayer(bool localMultiEnabled, bool singleAdventureMode)
    {
        return localMultiEnabled && singleAdventureMode;
    }

    /// <summary>日志用的判据说明（复测时一眼能看出为什么跳过）。</summary>
    internal static string DescribeSkip(bool skipped)
    {
        return skipped
            ? "本地多控：所有席位同机，跳过等全员离店"
            : "非本地多控：保持原版等全员离店";
    }
}

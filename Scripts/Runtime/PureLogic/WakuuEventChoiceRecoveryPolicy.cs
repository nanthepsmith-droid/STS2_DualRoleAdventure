namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 瓦库事件自动选择的「执行失败」判据（纯逻辑，可单测）。
///
/// 背景（2026-11-30 实机软锁，r420）：原版 <c>EventOption.Chosen()</c> 先把 <c>WasChosen</c> 置 true、
/// 再执行效果；而 <c>DisableOnChosen</c> 默认 true ⇒ 一旦效果中途抛异常，**这个选项就永久失效**，
/// 页面不会推进，之后任何点击（包括真人）都只是空操作（`Chosen()` 直接返回）。
/// 原版自己的 <c>EventSynchronizer.ChooseOrFinish</c> 在这种情况下会调 <c>EventModel.FinishAfterFault()</c>
/// 让房间出现 Proceed；我们直调 <c>Chosen()</c> 绕过了那一层，所以必须在这里补上同款收尾。
/// </summary>
internal static class WakuuEventChoiceRecoveryPolicy
{
    /// <summary>
    /// 选项已被标记选择（<c>WasChosen</c>）却仍停在事件里 ⇒ 只能按原版故障收尾结束事件。
    /// 事件已经 finished 时什么都不用做（正常路径）。
    /// </summary>
    internal static bool ShouldFinishAfterFault(bool eventFinished, bool optionWasChosen)
    {
        return !eventFinished && optionWasChosen;
    }

    /// <summary>
    /// 本地席位的事件必须等**事件房间真正就位**再自动选。
    ///
    /// 原版有些选项会对房间 UI 动手（实证：`WaterfallOfObviousSecrets` 首页在
    /// <c>LocalContext.IsMe(Owner)</c> 时执行 <c>NEventRoom.Instance.SetPortrait(...)</c>），
    /// 而我们的自动选择挂在 <c>EventSynchronizer.BeginEvent</c> 之后 —— 此刻
    /// <c>EventRoom.EnterInternal</c> 还没走到 <c>NEventRoom.Create</c> ⇒ <c>NEventRoom.Instance</c> 为 null ⇒ NRE。
    /// 后台席位不走这条分支（IsMe 为 false），所以只有"前台那一个瓦库"会炸。
    /// </summary>
    internal static bool ShouldWaitForEventRoom(bool ownerIsLocal, bool roomShowsThisEvent, bool eventFinished)
    {
        return !eventFinished && ownerIsLocal && !roomShowsThisEvent;
    }

    /// <summary>
    /// 本页所有可选项都已 <c>WasChosen</c>、事件却还没结束 ⇒ 上一次执行中途抛异常的残留。
    /// 这种页面无法再推进（再选是空操作），必须走故障收尾，否则自动选择会空转成死循环。
    /// </summary>
    internal static bool IsPagePoisoned(bool eventFinished, int selectableCount, int unchosenSelectableCount)
    {
        return !eventFinished && selectableCount > 0 && unchosenSelectableCount == 0;
    }
}

using HarmonyLib;
using LocalMultiControl.Scripts.Runtime;
using MegaCrit.Sts2.Core.Nodes.CommonUi;

namespace LocalMultiControl.Scripts.Patch;

/// <summary>
/// r475（P3 SL）：「重开本房 / 原地读档」期间吞掉**原版热键**（ESC 暂停、结束回合、抽牌堆 / 弃牌堆、地图、确认 …）。
///
/// 为什么还要这一层：全屏遮罩（<see cref="LocalInputSwallowGuard"/>）靠"`_input` 倒序先拿到事件"，
/// 但**手柄按键不走 GUI**、键盘焦点也未必落在遮罩上 ⇒ 只靠遮罩不够确定。
/// 原版所有热键最终都走 <see cref="NHotkeyManager._UnhandledInput"/>，在这里加一道闸门就是**确定性**的
/// （同一个闸门 `NInputManagerPatch` 里也加了一条，覆盖控制器方向键 / LT 组合那条路）。
///
/// 闸门没开时行为与原来**完全一致**（只多一次静态布尔判断）。
/// </summary>
[HarmonyPatch(typeof(NHotkeyManager), nameof(NHotkeyManager._UnhandledInput))]
internal static class NHotkeyManagerInputSwallowPatch
{
    [HarmonyPrefix]
    private static bool Prefix()
    {
        return !LocalInputSwallowGuard.IsActive;
    }
}

using System;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 手动切人来源的白名单（2026-12-01 修 r103 老坑复发时提取，纯逻辑、可单测）。
///
/// 为什么需要白名单：`NoteManualSwitchToWakuu` 只在"玩家自己选择看瓦库"时登记本回合名额；
/// 自动化自己造成的切换（看门狗 tick / 奖励临时切归属 / 合并奖励领取）**不能**登记，
/// 否则自动切走的名额会被误算成"玩家已选择"。
///
/// ⚠ 2026-12-01 实机教训：白名单原来只有 `hotkey` / `player-state` 两类，漏掉了
/// 「战斗界面 Ping 上下按钮（`combat-ui-*`）」与「手柄组合键（`gamepad:*`）」——
/// 从这两个入口切到瓦库时不会登记，于是同一个 tick 就把它弹回真人
/// （现象 = "每回合第一次切视角等于没切，第二次才停住"）。入口是哪一个不重要，
/// **玩家手动按的都要算**。
/// </summary>
internal static class WakuuManualSwitchSourcePolicy
{
    /// <summary>这些前缀代表"玩家手动操作"（来源字符串由各入口自己拼，见 LocalControlSwitchGuard 的调用点）。</summary>
    private static readonly string[] ManualPrefixes =
    {
        "hotkey",       // Tab / ] / R / /、Shift+Tab / [ / T、小键盘号位、自定义绑定
        "player-state", // 顶部状态条箭头 / 右键该行
        "combat-ui",    // 战斗界面 Ping 右侧上下切人按钮
        "gamepad",      // 手柄 LT+右摇杆
    };

    internal static bool IsManualSwitchSource(string? source)
    {
        if (string.IsNullOrEmpty(source))
        {
            return false;
        }

        foreach (string prefix in ManualPrefixes)
        {
            if (source.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

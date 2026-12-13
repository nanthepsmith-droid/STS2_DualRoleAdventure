using System;
using System.Collections.Generic;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 可改键的动作（2026-12-01 候选-5 的第一批：只做切人两个动作；2026-12-07 补上幽灵手牌；
/// 2026-12-13 补上「强行结束托管回合」，对应 TODO.md §P2·可改键扩展）。
/// </summary>
internal enum ControlAction
{
    /// <summary>切到下一个受控角色（原版默认 Tab / ] / R / /）。</summary>
    SwitchNext,

    /// <summary>切到上一个受控角色（原版默认 Shift+Tab / [ / T）。</summary>
    SwitchPrevious,

    /// <summary>开关幽灵手牌（旧版写死 F8）。</summary>
    ToggleGhostHands,

    /// <summary>强行结束托管席位（战神 / 瓦库形态）本回合 —— 战斗界面按钮的键盘等价物（默认 F12）。</summary>
    ForceEndTurn,
}

/// <summary>
/// 一条按键绑定（纯逻辑：只存 Godot <c>Key</c> 的整数值与修饰键，不引用 Godot 类型 ⇒ 可单测）。
/// </summary>
internal readonly struct ControlKeyBinding : IEquatable<ControlKeyBinding>
{
    public ControlKeyBinding(int key, bool shift = false, bool ctrl = false, bool alt = false)
    {
        Key = key;
        Shift = shift;
        Ctrl = ctrl;
        Alt = alt;
    }

    public int Key { get; }

    public bool Shift { get; }

    public bool Ctrl { get; }

    public bool Alt { get; }

    /// <summary>是否是一次合法的绑定（必须有主键；Godot 的 0 表示未设置）。</summary>
    public bool IsValid => Key > 0;

    /// <summary>按键事件是否命中这条绑定（修饰键必须完全一致，避免 Tab 与 Shift+Tab 互相触发）。</summary>
    public bool Matches(int key, bool shift, bool ctrl, bool alt)
    {
        return Key == key && Shift == shift && Ctrl == ctrl && Alt == alt;
    }

    public bool Equals(ControlKeyBinding other)
    {
        return Key == other.Key && Shift == other.Shift && Ctrl == other.Ctrl && Alt == other.Alt;
    }

    public override bool Equals(object? obj)
    {
        return obj is ControlKeyBinding other && Equals(other);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Key, Shift, Ctrl, Alt);
    }

    /// <summary>调试用短描述（键名由 UI 层用 `OS.GetKeycodeString` 补，这里只给"有无修饰"的骨架）。</summary>
    public string DescribeSuffix()
    {
        string text = string.Empty;
        if (Ctrl)
        {
            text += "Ctrl+";
        }

        if (Alt)
        {
            text += "Alt+";
        }

        if (Shift)
        {
            text += "Shift+";
        }

        return text;
    }
}

/// <summary>
/// 可改键的纯逻辑：合法性与冲突检测（2026-12-01 候选-5）。
///
/// 设计取舍：
/// 1. **未自定义 = 完全走旧逻辑**（`null` 表示"默认"）—— 这样老玩家升级后键位一个字都不变，
///    只有主动改过的那一个动作才换成新键；
/// 2. 只要主键，不接受"只有修饰键"的绑定（否则按住 Shift 就会触发）；
/// 3. 冲突检测按"同键同修饰"判 —— 两个动作绑同一个组合时会互相抢，必须在保存前拒绝。
/// </summary>
internal static class ControlBindingPolicy
{
    /// <summary>Godot 里纯修饰键的键码段（Shift/Ctrl/Alt/Meta 及其左右版本），一律不接受为绑定。</summary>
    private static bool IsModifierOnlyKey(int key)
    {
        // Godot 4: Shift=4194325, Ctrl=4194326, Meta=4194327, Alt=4194328；
        // 左右版本 = 主键 + 1（L 为奇数、R 为偶数，见 Key 枚举）。这里按区间判断最省事：
        // 4194325..4194334 覆盖 Shift/Ctrl/Meta/Alt 及左右。
        return key >= 4194325 && key <= 4194334;
    }

    /// <summary>
    /// 尝试把一次按键事件变成绑定。<paramref name="rejectReason"/> 给 UI/日志直接用。
    /// </summary>
    public static bool TryCapture(int key, bool shift, bool ctrl, bool alt, out ControlKeyBinding binding, out string rejectReason)
    {
        binding = default;
        rejectReason = string.Empty;

        if (key <= 0)
        {
            rejectReason = "没有主键（只有修饰键或空事件）";
            return false;
        }

        if (IsModifierOnlyKey(key))
        {
            rejectReason = "只按了修饰键，需要一个主键";
            return false;
        }

        // 鼠标键（Godot 鼠标键码在 1..8 附近）不参与键盘绑定 —— 这里只收键盘。
        if (key <= 8)
        {
            rejectReason = "鼠标键不能作为键盘快捷键";
            return false;
        }

        binding = new ControlKeyBinding(key, shift, ctrl, alt);
        return true;
    }

    /// <summary>
    /// 冲突检测：<paramref name="candidate"/> 是否与**其它**动作已绑定的组合相同。
    /// 返回冲突的动作（null = 不冲突）。
    /// </summary>
    public static ControlAction? FindConflict(
        ControlAction action,
        in ControlKeyBinding candidate,
        IReadOnlyDictionary<ControlAction, ControlKeyBinding>? bindings)
    {
        if (bindings == null)
        {
            return null;
        }

        foreach (KeyValuePair<ControlAction, ControlKeyBinding> pair in bindings)
        {
            if (pair.Key == action)
            {
                continue;
            }

            if (pair.Value.IsValid && pair.Value.Equals(candidate))
            {
                return pair.Key;
            }
        }

        return null;
    }

    /// <summary>动作的中文名（日志/提示用；UI 里另走本地化）。</summary>
    public static string DescribeAction(ControlAction action)
    {
        return action switch
        {
            ControlAction.SwitchNext => "切到下一位",
            ControlAction.SwitchPrevious => "切到上一位",
            ControlAction.ToggleGhostHands => "开关幽灵手牌",
            ControlAction.ForceEndTurn => "强行结束托管回合",
            _ => action.ToString(),
        };
    }
}

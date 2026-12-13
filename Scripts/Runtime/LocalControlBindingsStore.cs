using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 可改键的持久化与"捕获下一次按键"会话（2026-12-01 候选-5）。
///
/// 存储：`user://dual_role_adventure_controls.json`（与 `vakuu_autopilot.json` 同目录，
/// **单独一份文件**，避免和托管开关混在一起被旧版本的整份覆盖写回冲掉）。
/// 语义：**没有条目的动作 = 用旧版写死的键位**（默认行为逐字不变）；只有改过的动作才走新键。
/// </summary>
internal static class LocalControlBindingsStore
{
    private const string FileName = "user://dual_role_adventure_controls.json";

    private static readonly Dictionary<ControlAction, ControlKeyBinding> _bindings = new();

    private static bool _loaded;

    private static ControlAction? _pendingCapture;

    /// <summary>捕获态开始时刻：超过 <see cref="CaptureTimeoutMs"/> 自动放弃（避免玩家忘了自己处于捕获态）。</summary>
    private static long _captureStartedMs;

    private const long CaptureTimeoutMs = 30_000L;

    public static string ConfigFilePath => ProjectSettings.GlobalizePath(FileName);

    /// <summary>
    /// 绑定集或「等待按键」状态发生变化（成功绑定 / 恢复默认 / Esc 取消 / 超时）。
    /// 设置页用它把按钮文字从「请按键…」刷新回当前按键 —— 2026-12-13 用户实机反馈：
    /// 原来只有点击那一刻改了文字，捕获结束后按钮一直停在「请按键…（Esc 取消）」。
    /// </summary>
    public static event Action? Changed;

    /// <summary>是否正处在"等玩家按下一个键"的状态（此时按键会被吃掉，不触发切人）。</summary>
    public static bool IsCapturing => _pendingCapture.HasValue;

    public static ControlAction? PendingCaptureAction => _pendingCapture;

    public static void LoadIfNeeded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        try
        {
            string path = ConfigFilePath;
            if (!File.Exists(path))
            {
                return;
            }

            ControlBindingsDto? dto = JsonSerializer.Deserialize<ControlBindingsDto>(File.ReadAllText(path));
            if (dto?.Bindings == null)
            {
                return;
            }

            foreach (KeyValuePair<string, ControlKeyDto> pair in dto.Bindings)
            {
                if (!Enum.TryParse(pair.Key, ignoreCase: true, out ControlAction action))
                {
                    continue;
                }

                var binding = new ControlKeyBinding(pair.Value.Key, pair.Value.Shift, pair.Value.Ctrl, pair.Value.Alt);
                if (binding.IsValid)
                {
                    _bindings[action] = binding;
                }
            }

            LocalMultiControlLogger.Info(
                $"自定义快捷键已加载: {DescribeAll()}, 文件={path}");
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"自定义快捷键读取失败（按默认键位）: {exception.Message}");
        }
    }

    /// <summary>该动作是否被玩家改过（false ⇒ 调用方走旧版写死的键位）。</summary>
    public static bool HasCustom(ControlAction action)
    {
        LoadIfNeeded();
        return _bindings.ContainsKey(action);
    }

    public static bool TryGetCustom(ControlAction action, out ControlKeyBinding binding)
    {
        LoadIfNeeded();
        return _bindings.TryGetValue(action, out binding);
    }

    /// <summary>开始捕获：下一次按键释放会被 <see cref="TryConsumeCapture"/> 吃掉并绑定。</summary>
    public static void BeginCapture(ControlAction action)
    {
        _pendingCapture = action;
        _captureStartedMs = System.Environment.TickCount64;
        LocalMultiControlLogger.Info($"自定义快捷键：等待为「{ControlBindingPolicy.DescribeAction(action)}」按下新按键…");
    }

    public static void CancelCapture()
    {
        if (_pendingCapture == null)
        {
            return;
        }

        _pendingCapture = null;
        NotifyChanged();
    }

    /// <summary>
    /// 处理捕获态的一次按键。<paramref name="message"/> 直接给 UI / 全屏提示用。
    /// 返回 true = 这次按键被捕获流程消费（调用方不要再当成切人热键处理）。
    /// </summary>
    public static bool TryConsumeCapture(int key, bool shift, bool ctrl, bool alt, out string message)
    {
        message = string.Empty;
        if (_pendingCapture is not { } action)
        {
            return false;
        }

        // 超时自动放弃：捕获态挂太久会把玩家的正常输入一直吃掉。
        if (System.Environment.TickCount64 - _captureStartedMs > CaptureTimeoutMs)
        {
            _pendingCapture = null;
            NotifyChanged();
            message = "改键已超时取消";
            LocalMultiControlLogger.Info("自定义快捷键：捕获超时，已自动取消");
            return true;
        }

        // Esc = 放弃改键（避免玩家卡在捕获态里出不来）。
        if (key == (int)Key.Escape)
        {
            _pendingCapture = null;
            NotifyChanged();
            message = "已取消改键";
            LocalMultiControlLogger.Info("自定义快捷键：玩家按 Esc 取消了本次改键");
            return true;
        }

        if (!ControlBindingPolicy.TryCapture(key, shift, ctrl, alt, out ControlKeyBinding binding, out string reject))
        {
            // 不退出捕获态：玩家可以再按一个合法的键（原来就是这个行为）。
            message = "这个键不能用作快捷键：" + reject;
            LocalMultiControlLogger.Warn($"自定义快捷键：拒绝绑定（{reject}）");
            return true;
        }

        ControlAction? conflict = ControlBindingPolicy.FindConflict(action, in binding, _bindings);
        if (conflict is { } other)
        {
            _pendingCapture = null;
            NotifyChanged();
            message = $"该组合已被「{ControlBindingPolicy.DescribeAction(other)}」占用";
            LocalMultiControlLogger.Warn($"自定义快捷键：冲突，{ControlBindingPolicy.DescribeAction(action)} 与 {ControlBindingPolicy.DescribeAction(other)} 都用这一组");
            return true;
        }

        _bindings[action] = binding;
        _pendingCapture = null;
        Save();
        string keyName = DescribeKey(binding);
        message = $"「{ControlBindingPolicy.DescribeAction(action)}」已设为 {keyName}";
        LocalMultiControlLogger.Info($"自定义快捷键已更新: {ControlBindingPolicy.DescribeAction(action)}={keyName}, 文件={ConfigFilePath}");
        return true;
    }

    /// <summary>恢复某个动作的默认键位（= 删掉条目，回到旧版写死的逻辑）。</summary>
    public static bool Reset(ControlAction action)
    {
        LoadIfNeeded();
        if (!_bindings.Remove(action))
        {
            return false;
        }

        Save();
        LocalMultiControlLogger.Info($"自定义快捷键已恢复默认: {ControlBindingPolicy.DescribeAction(action)}");
        return true;
    }

    /// <summary>键名（给 UI / 日志；捕获态之外也能用）。</summary>
    public static string DescribeKey(in ControlKeyBinding binding)
    {
        if (!binding.IsValid)
        {
            return "未设置";
        }

        string keyName;
        try
        {
            keyName = OS.GetKeycodeString((Key)binding.Key);
        }
        catch
        {
            keyName = "#" + binding.Key;
        }

        if (string.IsNullOrWhiteSpace(keyName))
        {
            keyName = "#" + binding.Key;
        }

        return binding.DescribeSuffix() + keyName;
    }

    public static string DescribeAll()
    {
        if (_bindings.Count == 0)
        {
            return "全部默认";
        }

        List<string> parts = new();
        foreach (KeyValuePair<ControlAction, ControlKeyBinding> pair in _bindings)
        {
            parts.Add($"{pair.Key}={DescribeKey(pair.Value)}");
        }

        return string.Join(", ", parts);
    }

    private static void Save()
    {
        try
        {
            string path = ConfigFilePath;
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            ControlBindingsDto dto = new();
            foreach (KeyValuePair<ControlAction, ControlKeyBinding> pair in _bindings)
            {
                dto.Bindings[pair.Key.ToString()] = new ControlKeyDto
                {
                    Key = pair.Value.Key,
                    Shift = pair.Value.Shift,
                    Ctrl = pair.Value.Ctrl,
                    Alt = pair.Value.Alt,
                };
            }

            File.WriteAllText(path, JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"自定义快捷键写入失败（本次改动只在内存生效）: {exception.Message}");
        }
        finally
        {
            // 写盘失败也要通知：绑定已在内存生效，界面文字必须跟上。
            NotifyChanged();
        }
    }

    /// <summary>广播「绑定 / 捕获态变化」，异常不外溢（界面刷新失败不能影响改键本身）。</summary>
    private static void NotifyChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"自定义快捷键变化通知失败（界面可能不同步）: {exception.Message}");
        }
    }

    private sealed class ControlBindingsDto
    {
        public int Version { get; set; } = 1;

        public Dictionary<string, ControlKeyDto> Bindings { get; set; } = new();
    }

    private sealed class ControlKeyDto
    {
        public int Key { get; set; }

        public bool Shift { get; set; }

        public bool Ctrl { get; set; }

        public bool Alt { get; set; }
    }
}

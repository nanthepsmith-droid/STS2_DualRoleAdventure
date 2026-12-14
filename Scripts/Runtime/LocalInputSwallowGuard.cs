using System;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 读档期间的**严格输入封锁**（P3 SL，r475）。
///
/// 为什么需要：`重开本房 / 原地读档` 是一条最长十几秒的链路（等写盘 ≤10s → 黑幕 → `CleanUp` → 重建 → `LoadRun`），
/// 期间画面还在、暂停菜单刚被关掉 ⇒ 玩家手一抖就可能点进房间 / 打出一张牌。
/// r473~r474 只靠 `FadeOut` 黑幕兜着（4 次实机没出事），本条把它变成硬闸门。
///
/// 机制（三层，都不碰游戏数据）：
/// <list type="number">
/// <item>一个全屏 <see cref="Control"/> 挂在 <c>NGame</c> 的**最后一个子节点**上 —— Godot 的 `_input`
///   按树序**倒序**分发 ⇒ 我们最先拿到事件，收到就 `SetInputAsHandled()`，后面的 `_input` / GUI /
///   `_unhandled_input`（原版热键 `NHotkeyManager`、我们自己的 `NInputManager` 补丁）全都收不到；</item>
/// <item>同节点 `MouseFilter = Stop`：万一某个节点比我们先拿到 `_input`，鼠标点击仍会落到这个全屏控件上；</item>
/// <item>每帧把自己挪回最后一个子节点 —— `LoadRun` 会往 `NGame` 下加新节点，不挪就会漏。</item>
/// </list>
///
/// ⚠ **安全阀**：最长 <see cref="InputSwallowPolicy.MaxSwallowMs"/> 自动解除并 WARN。
/// 这条闸门挂上后玩家完全没法操作，绝不允许异常路径把人永久锁死。
/// </summary>
internal static class LocalInputSwallowGuard
{
    private static LocalInputSwallowNode? _active;

    /// <summary>闸门此刻是否真的在吞输入（节点被外部移除时立刻变 false）。</summary>
    internal static bool IsActive
        => _active != null && GodotObject.IsInstanceValid(_active) && _active.IsInsideTree();

    /// <summary>开闸。重复调用只记一条（同一个读档链路里可能被两处调用）。</summary>
    internal static void Begin(string source)
    {
        try
        {
            if (IsActive)
            {
                LocalMultiControlLogger.Info($"读档输入封锁已在生效中，忽略重复请求: source={source}, active={_active!.Source}");
                return;
            }

            NGame? game = NGame.Instance;
            if (game == null)
            {
                LocalMultiControlLogger.Warn($"读档输入封锁未启用：NGame.Instance 为空。 source={source}");
                return;
            }

            LocalInputSwallowNode node = new(source);
            game.AddChildSafely(node);
            node.MoveToLastChild();
            node.TreeExited += () => OnNodeExited(node);
            _active = node;
            LocalMultiControlLogger.Info(
                $"读档输入封锁已启用（鼠标/键盘/手柄全吞，上限 {InputSwallowPolicy.MaxSwallowMs}ms）: source={source}");
        }
        catch (Exception exception)
        {
            // 封锁失败不该打断读档本身：最坏也就是回到 r474 的"只靠黑幕"。
            LocalMultiControlLogger.Warn($"读档输入封锁启用失败（继续读档，退回只靠黑幕）: {exception.Message}");
        }
    }

    /// <summary>解闸（成功 / 失败 / 异常三条路径都必须走到）。</summary>
    internal static void End(string reason)
    {
        LocalInputSwallowNode? node = _active;
        _active = null;
        if (node == null)
        {
            return;
        }

        try
        {
            LocalMultiControlLogger.Info(
                $"读档输入封锁已解除: source={node.Source}, reason={reason}, "
                + $"吞掉事件={node.SwallowedCount}, 持续={node.ElapsedMs}ms");

            if (GodotObject.IsInstanceValid(node))
            {
                node.QueueFree();
            }
        }
        catch (Exception exception)
        {
            LocalMultiControlLogger.Warn($"读档输入封锁解除时异常（节点留在树上也无害，已不再吞输入）: {exception.Message}");
        }
    }

    /// <summary>超时兜底（由节点自己在 `_Process` 里调）。</summary>
    internal static void NotifyTimedOut(LocalInputSwallowNode node)
    {
        if (!ReferenceEquals(_active, node))
        {
            return;
        }

        LocalMultiControlLogger.Warn(
            $"读档输入封锁超时自动解除（>{InputSwallowPolicy.MaxSwallowMs}ms）: source={node.Source}, "
            + $"吞掉事件={node.SwallowedCount} —— 说明读档链路卡住了，把这几行连同上下文日志发我。");
        End("timeout");
    }

    private static void OnNodeExited(LocalInputSwallowNode node)
    {
        if (!ReferenceEquals(_active, node))
        {
            // 正常 End 的路径：静态引用已先清掉，QueueFree 时走到这里属预期。
            return;
        }

        _active = null;
        LocalMultiControlLogger.Warn(
            $"读档输入封锁节点被外部移除（已视为解除）: source={node.Source}, 吞掉事件={node.SwallowedCount}");
    }
}

/// <summary>
/// 全屏输入吞掉节点。**不画任何东西**（只做命中测试），`ZIndex` 拉高只是为了在"万一走到 GUI"时盖在最上面。
/// </summary>
internal sealed partial class LocalInputSwallowNode : Control
{
    private readonly long _startedAtMs = (long)Time.GetTicksMsec();
    private int _swallowed;

    internal LocalInputSwallowNode(string source)
    {
        Source = source;
        Name = "LocalInputSwallowGuard";
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        // 读档链路会 await 很久；保证 `_Process` / `_input` 不被任何 pause / 继承设置掐掉。
        ProcessMode = ProcessModeEnum.Always;
        ZIndex = 4095;
    }

    internal string Source { get; }

    internal int SwallowedCount => _swallowed;

    internal long ElapsedMs => (long)Time.GetTicksMsec() - _startedAtMs;

    public override void _Ready()
    {
        // 进树后立刻抢到"最后一个子节点"的位置（`Begin` 里也挪过一次，这里是防进树顺序被引擎调整）。
        MoveToLastChild();
    }

    public override void _Input(InputEvent inputEvent)
    {
        try
        {
            if (inputEvent == null || !InputSwallowPolicy.ShouldSwallow(true, IsInsideTree()))
            {
                return;
            }

            _swallowed++;
            GetViewport()?.SetInputAsHandled();
        }
        catch
        {
            // 输入回调里抛异常会刷屏；此处静默（真正的判据/解除都在别处）。
        }
    }

    public override void _Process(double delta)
    {
        // 读档过程中 `LoadRun` 会往 NGame 下加节点 ⇒ 必须一直保持在最后，否则事件先到别人手里。
        MoveToLastChild();

        if (InputSwallowPolicy.HasTimedOut(_startedAtMs, (long)Time.GetTicksMsec()))
        {
            LocalInputSwallowGuard.NotifyTimedOut(this);
        }
    }

    /// <summary>把本节点挪到父节点的最后一个子节点位（Godot 的 `_input` 倒序分发 ⇒ 最后 = 最先收到事件）。</summary>
    internal void MoveToLastChild()
    {
        try
        {
            Node? parent = GetParent();
            if (parent == null)
            {
                return;
            }

            int lastIndex = parent.GetChildCount() - 1;
            if (lastIndex >= 0 && GetIndex() != lastIndex)
            {
                parent.MoveChild(this, lastIndex);
            }
        }
        catch
        {
            // 父节点正在被清理时挪子节点会抛：忽略，下一帧再试。
        }
    }
}

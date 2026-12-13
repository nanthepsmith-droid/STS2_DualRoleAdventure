using System.Collections.Generic;
using LocalMultiControl.Scripts.Runtime;
using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 可改键的纯逻辑（2026-12-01 候选-5）：合法绑定 / 修饰键严格匹配 / 冲突检测。
/// 运行期行为（真的改键生效）只能实机验，这里钉的是"不许出现只按修饰键就被当成快捷键"这类坑。
/// </summary>
[TestFixture]
public class ControlBindingPolicyTests
{
    [Test]
    public void 只按修饰键不算合法绑定()
    {
        // 4194325 = Godot Key.Shift
        Assert.That(ControlBindingPolicy.TryCapture(4194325, true, false, false, out _, out string reason), Is.False);
        Assert.That(reason, Does.Contain("修饰键"));
    }

    [Test]
    public void 鼠标键不算合法绑定()
    {
        Assert.That(ControlBindingPolicy.TryCapture(1, false, false, false, out _, out _), Is.False);
    }

    [Test]
    public void 普通按键加修饰键可以绑定()
    {
        Assert.That(
            ControlBindingPolicy.TryCapture((int)'Q', shift: true, ctrl: false, alt: false, out ControlKeyBinding binding, out _),
            Is.True);
        Assert.That(binding.Key, Is.EqualTo((int)'Q'));
        Assert.That(binding.Shift, Is.True);
        Assert.That(binding.DescribeSuffix(), Does.Contain("Shift+"));
    }

    [Test]
    public void 修饰键必须完全一致才算命中()
    {
        var binding = new ControlKeyBinding((int)'Q');

        Assert.That(binding.Matches((int)'Q', shift: false, ctrl: false, alt: false), Is.True);
        // 按住 Shift 按 Q 不应触发「无修饰」的绑定（否则 Tab / Shift+Tab 会互相抢）。
        Assert.That(binding.Matches((int)'Q', shift: true, ctrl: false, alt: false), Is.False);
    }

    [Test]
    public void 同组合绑到另一个动作时判冲突()
    {
        var bindings = new Dictionary<ControlAction, ControlKeyBinding>
        {
            [ControlAction.SwitchNext] = new((int)'Q'),
        };

        var candidate = new ControlKeyBinding((int)'Q');
        Assert.That(
            ControlBindingPolicy.FindConflict(ControlAction.SwitchPrevious, in candidate, bindings),
            Is.EqualTo(ControlAction.SwitchNext));
    }

    [Test]
    public void 同一个动作重复绑定自己不算冲突()
    {
        var bindings = new Dictionary<ControlAction, ControlKeyBinding>
        {
            [ControlAction.SwitchNext] = new((int)'Q'),
        };

        var candidate = new ControlKeyBinding((int)'Q');
        Assert.That(ControlBindingPolicy.FindConflict(ControlAction.SwitchNext, in candidate, bindings), Is.Null);
    }

    [Test]
    public void 每个可改键动作都有中文说明()
    {
        // 新加动作忘了补 DescribeAction ⇒ 日志 / 提示里会出现英文枚举名（如 ForceEndTurn）。
        foreach (ControlAction action in System.Enum.GetValues<ControlAction>())
        {
            Assert.That(
                ControlBindingPolicy.DescribeAction(action),
                Is.Not.EqualTo(action.ToString()),
                $"{action} 缺少中文说明");
        }
    }

    [Test]
    public void 强行结束托管回合参与冲突检测()
    {
        var bindings = new Dictionary<ControlAction, ControlKeyBinding>
        {
            [ControlAction.ForceEndTurn] = new((int)'Q'),
        };

        var candidate = new ControlKeyBinding((int)'Q');
        Assert.That(
            ControlBindingPolicy.FindConflict(ControlAction.SwitchNext, in candidate, bindings),
            Is.EqualTo(ControlAction.ForceEndTurn));
    }
}

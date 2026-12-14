using LocalMultiControl.Scripts.Runtime;

using NUnit.Framework;

namespace LocalMultiControl.Tests;

/// <summary>
/// 2026-12-14 r473（P3 局内 SL 第一版）：「原地读档」的前置判据。
///
/// 危险动作是 `RunManager.CleanUp()`（拆同步器 / 断网络 / 清 State），所以**任何一条前置不成立
/// 都必须交回旧链路**（回主菜单 + 快速读档），不能半拆局。
/// </summary>
[TestFixture]
public class InPlaceReloadPolicyTests
{
    private static bool ShouldAttempt(
        bool sessionEnabled,
        bool runInProgress,
        bool isNetworkClient,
        bool envDisabled,
        out string skipReason)
    {
        return InPlaceReloadPolicy.ShouldAttempt(
            sessionEnabled, runInProgress, isNetworkClient, envDisabled, out skipReason);
    }

    [Test]
    public void 前置齐全时尝试原地读档()
    {
        Assert.That(
            ShouldAttempt(
                sessionEnabled: true,
                runInProgress: true,
                isNetworkClient: false,
                envDisabled: false,
                out string skipReason),
            Is.True);
        Assert.That(skipReason, Is.Empty);
    }

    [Test]
    public void 环境变量可强制走旧链路()
    {
        Assert.That(
            ShouldAttempt(
                sessionEnabled: true,
                runInProgress: true,
                isNetworkClient: false,
                envDisabled: true,
                out string reason),
            Is.False);
        Assert.That(reason, Is.EqualTo("env-disabled"));

        Assert.That(InPlaceReloadPolicy.IsDisabledByEnvironment("0"), Is.True);
        Assert.That(InPlaceReloadPolicy.IsDisabledByEnvironment("off"), Is.True);
        Assert.That(InPlaceReloadPolicy.IsDisabledByEnvironment("FALSE"), Is.True);
        Assert.That(InPlaceReloadPolicy.IsDisabledByEnvironment("1"), Is.False);
        Assert.That(InPlaceReloadPolicy.IsDisabledByEnvironment(null), Is.False);
        Assert.That(InPlaceReloadPolicy.IsDisabledByEnvironment(string.Empty), Is.False);
    }

    [Test]
    public void 会话没开时不尝试()
    {
        Assert.That(
            ShouldAttempt(
                sessionEnabled: false,
                runInProgress: true,
                isNetworkClient: false,
                envDisabled: false,
                out string reason),
            Is.False);
        Assert.That(reason, Is.EqualTo("session-disabled"));
    }

    [Test]
    public void 没进局时不尝试()
    {
        Assert.That(
            ShouldAttempt(
                sessionEnabled: true,
                runInProgress: false,
                isNetworkClient: false,
                envDisabled: false,
                out string reason),
            Is.False);
        Assert.That(reason, Is.EqualTo("run-not-in-progress"));
    }

    [Test]
    public void 客户端席位不读档()
    {
        Assert.That(
            ShouldAttempt(
                sessionEnabled: true,
                runInProgress: true,
                isNetworkClient: true,
                envDisabled: false,
                out string reason),
            Is.False);
        Assert.That(reason, Is.EqualTo("network-client"));
    }
}

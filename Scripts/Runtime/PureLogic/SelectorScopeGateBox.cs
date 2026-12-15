using System;
using System.Threading;
using System.Threading.Tasks;

namespace LocalMultiControl.Scripts.Runtime;

/// <summary>
/// 托管出牌「全局选择器闸门」的**可换代闸门盒**（r477，纯逻辑可单测）。
///
/// 背景（2026-12-15 实机，待查-20）：原来闸门是一个静态只读 <c>SemaphoreSlim(1,1)</c>。
/// 上一场战斗在战神出牌途中结束时，出牌循环的 await 既不会完成也不会抛 ⇒ <c>finally</c> 永不执行 ⇒
/// 闸门被那条死任务**永久占住**。换战斗复位（<c>ResetSelectorScopeLeases</c>）只清了租约账本，没动闸门，
/// 于是下一场战神轮到自己时在 <c>WaitAsync()</c> 上死等，结束回合门差一席、整场推不动。
///
/// **本类的语义**：闸门按「代」管理。
/// <list type="bullet">
///   <item>`EnterAsync` 在**当前代**上排队（分段等待，便于发出"疑似死等"探针；总等待超过
///   <see cref="WaitTimeoutMs"/> 则**超时放行**，按并发档语义继续 —— 宁可短暂重叠，不可卡死）；</item>
///   <item>`Rotate` 给"换战斗 / 退局"复位枢纽用：把当前代**整体作废**并换成全新的闸门，同时取消旧代所有等待者
///   让它们改排新闸门（旧持有者视为已死，它之后带着旧票据归还只会动到被作废的旧对象，不影响新闸门）；</item>
///   <item>`Ticket.Release` 只释放自己占到的那一代；超时放行 / 并发档的票据归还为空操作。</item>
/// </list>
///
/// 与 r358 的 <see cref="SelectorScopeLeaseBook"/> 同一套口径：复位时**账本与闸门同源作废**。
/// </summary>
internal sealed class SelectorScopeGateBox
{
    /// <summary>等待超过这个时长仍未进入 ⇒ 调一次"疑似死等"回调（诊断探针，不改变等待行为）。</summary>
    internal const long SuspiciousWaitMs = 5_000L;

    /// <summary>
    /// 总等待上限：超过即超时放行（不占闸门继续往下走）。
    /// 取 60s 与 <c>SelectorScopeStaleMs</c> 同口径：租约账本在 60s 时也已经认定持有者已死，
    /// 只有到那时才允许重叠，避免把正常的慢回合（实测整轮 pass 最慢 ~98s 里的单张 46s）误判成死锁。
    /// </summary>
    internal const long WaitTimeoutMs = 60_000L;

    /// <summary>分段等待的粒度（毫秒）：到点没抢到就回到循环检查超时 / 发探针。</summary>
    internal const long ProbeStepMs = 500L;

    /// <summary>一代闸门：一个信号量 + 一个"本代已作废"的取消源。</summary>
    internal sealed class Generation
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public readonly CancellationTokenSource Stale = new();
    }

    /// <summary>
    /// 进入作用域的票据：<see cref="Held"/> = 真占到闸门（必须在 finally 调 <see cref="Release"/>）；
    /// <see cref="TimedOut"/> = 超时放行（没占到闸门，<see cref="Release"/> 为空操作）。
    /// </summary>
    internal sealed class Ticket
    {
        private readonly Generation? _generation;

        private Ticket(Generation? generation, bool held, bool timedOut, int generationNumber, long waitMs)
        {
            _generation = generation;
            Held = held;
            TimedOut = timedOut;
            GenerationNumber = generationNumber;
            WaitMs = waitMs;
        }

        internal bool Held { get; }

        internal bool TimedOut { get; }

        /// <summary>占到/超时那一刻的闸门代数（诊断日志用）。</summary>
        internal int GenerationNumber { get; }

        /// <summary>这次进入总共等了多久（毫秒）。</summary>
        internal long WaitMs { get; }

        internal static Ticket NotHeld() => new Ticket(null, held: false, timedOut: false, generationNumber: 0, waitMs: 0);

        internal static Ticket HeldOn(Generation generation, int generationNumber, long waitMs)
            => new Ticket(generation, held: true, timedOut: false, generationNumber, waitMs);

        internal static Ticket TimedOutOn(int generationNumber, long waitMs)
            => new Ticket(null, held: false, timedOut: true, generationNumber, waitMs);

        /// <summary>
        /// 归还闸门：只释放自己占到的那一代。已被换代作废的旧闸门释放是无害的（没人再用它）；
        /// 超时放行 / 并发档的票据为空操作。
        /// </summary>
        internal void Release()
        {
            if (!Held || _generation == null)
            {
                return;
            }

            try
            {
                _generation.Semaphore.Release();
            }
            catch (SemaphoreFullException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private readonly object _lock = new();
    private Generation _current = new();
    private int _generationNumber;

    /// <summary>当前阀门的代数（复位一次 +1；诊断用）。</summary>
    internal int GenerationNumber
    {
        get
        {
            lock (_lock)
            {
                return _generationNumber;
            }
        }
    }

    /// <summary>
    /// 在当前代闸门上排队进入。
    /// <paramref name="nowMs"/> 注入时钟（运行时传 <c>Time.GetTicksMsec</c>，单测传假时钟）；
    /// <paramref name="onWaitSuspicious"/> 等待超过 <see cref="SuspiciousWaitMs"/> 时调一次（传累计等待毫秒），
    /// 只报一次、不打断等待。
    /// </summary>
    internal async Task<Ticket> EnterAsync(Func<long> nowMs, Action<long>? onWaitSuspicious = null)
    {
        long waitStartMs = nowMs();
        bool suspiciousReported = false;

        while (true)
        {
            Generation generation;
            int generationNumber;
            lock (_lock)
            {
                generation = _current;
                generationNumber = _generationNumber;
            }

            bool entered = false;
            try
            {
                while (true)
                {
                    long waitedMs = nowMs() - waitStartMs;
                    long remainingMs = WaitTimeoutMs - waitedMs;
                    if (remainingMs <= 0)
                    {
                        return Ticket.TimedOutOn(generationNumber, waitedMs);
                    }

                    long stepMs = remainingMs < ProbeStepMs ? remainingMs : ProbeStepMs;
                    if (await generation.Semaphore
                            .WaitAsync(TimeSpan.FromMilliseconds(stepMs), generation.Stale.Token)
                            .ConfigureAwait(false))
                    {
                        entered = true;
                        break;
                    }

                    long afterStepMs = nowMs() - waitStartMs;
                    if (!suspiciousReported && afterStepMs >= SuspiciousWaitMs)
                    {
                        suspiciousReported = true;
                        onWaitSuspicious?.Invoke(afterStepMs);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 复位换代把旧闸门整体作废（持有它的任务已死，等不到了）⇒ 改排新闸门继续等。
                // waitStartMs 不重置：总等待时长仍受 WaitTimeoutMs 约束。
                continue;
            }

            if (!entered)
            {
                continue;
            }

            // 抢到的一瞬间刚好被换代 ⇒ 这一代已作废：归还旧闸门后重新排新闸门（别和新人重叠）。
            bool stillCurrent;
            lock (_lock)
            {
                stillCurrent = ReferenceEquals(_current, generation);
            }

            if (!stillCurrent)
            {
                try
                {
                    generation.Semaphore.Release();
                }
                catch (SemaphoreFullException)
                {
                }
                catch (ObjectDisposedException)
                {
                }

                continue;
            }

            return Ticket.HeldOn(generation, generationNumber, nowMs() - waitStartMs);
        }
    }

    /// <summary>
    /// 换代：把当前闸门整体作废并换上一把全新的（旧持有者视为已死），同时取消旧代所有等待者
    /// 让它们改排新闸门。返回被作废那一代的编号；<paramref name="previousWasHeld"/> = 作废时旧闸门是否正被占用
    /// （用于复位点名日志：即使租约账本已被超龄剪枝清成 0，只要闸门还占着也要点名）。
    /// </summary>
    internal int Rotate(out bool previousWasHeld)
    {
        Generation previous;
        int previousNumber;
        lock (_lock)
        {
            previous = _current;
            previousNumber = _generationNumber;
            try
            {
                previousWasHeld = previous.Semaphore.CurrentCount == 0;
            }
            catch (ObjectDisposedException)
            {
                previousWasHeld = false;
            }

            _current = new Generation();
            _generationNumber = previousNumber + 1;
        }

        try
        {
            previous.Stale.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        return previousNumber;
    }
}

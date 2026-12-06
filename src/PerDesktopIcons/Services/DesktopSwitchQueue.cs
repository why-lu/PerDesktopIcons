namespace PerDesktopIcons.Services;

/// <summary>
/// 虚拟桌面切换的串行协调器：
/// - 同一时刻只执行一次切换（SemaphoreSlim 互斥）；
/// - 切换过程中若用户快速连按热键切到新桌面，取消当前进行中的“坐标等待/重试”阶段，
///   并把最新目标登记到 _pendingTarget，等当前文件搬移收尾后立刻追赶最新桌面，绝不丢目标。
/// 纯并发逻辑，不依赖 WinUI/COM，可直接单元测试。
/// </summary>
public sealed class DesktopSwitchQueue : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateLock = new();
    private string? _pendingTarget;
    private CancellationTokenSource? _activeSwitchCts;
    private bool _disposed;
    private volatile bool _isBusy;

    public bool IsSwitching => _isBusy;

    /// <summary>
    /// 请求切换到 targetKey。若有切换正在执行，会取消其可中断的等待阶段并记录最新目标；
    /// 当前调用者等待串行队列跑完后返回。
    /// </summary>
    public async Task EnqueueAsync(string targetKey, Func<string, CancellationToken, Task> executeSwitch)
    {
        if (_disposed || string.IsNullOrEmpty(targetKey))
        {
            return;
        }

        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }
            _pendingTarget = targetKey;
            try
            {
                // 打断正在进行的 ApplyPositions 轮询延迟，尽快收尾并切向用户最新目标
                _activeSwitchCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 忽略已释放的 CTS
            }
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            while (true)
            {
                string? next;
                CancellationTokenSource cts;
                lock (_stateLock)
                {
                    if (_disposed || _pendingTarget is null)
                    {
                        _isBusy = false;
                        return;
                    }
                    next = _pendingTarget;
                    _pendingTarget = null;
                    _activeSwitchCts?.Dispose();
                    cts = new CancellationTokenSource();
                    _activeSwitchCts = cts;
                    _isBusy = true;
                }

                try
                {
                    await executeSwitch(next, cts.Token).ConfigureAwait(false);
                }
                finally
                {
                    lock (_stateLock)
                    {
                        if (ReferenceEquals(_activeSwitchCts, cts))
                        {
                            _activeSwitchCts = null;
                        }
                    }
                    cts.Dispose();
                }
            }
        }
        finally
        {
            _isBusy = false;
            _gate.Release();
        }
    }

    /// <summary>
    /// 等待当前在途的切换（若有）在限定时间内收尾，供退出时防止 Dispose 与文件搬移并发争抢。
    /// 返回 true 表示队列已空闲，false 表示等待超时。
    /// </summary>
    public bool WaitForIdle(TimeSpan timeout)
    {
        if (!_isBusy)
        {
            return true;
        }
        if (_gate.Wait(timeout))
        {
            _gate.Release();
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _pendingTarget = null;
            try
            {
                // 仅取消正在执行的 CTS，由 EnqueueAsync 的 finally 统一 Dispose，
                // 避免在并发切换途中释放 _activeSwitchCts 或 _gate 引发 ObjectDisposedException。
                _activeSwitchCts?.Cancel();
            }
            catch (ObjectDisposedException) { }
        }
    }
}

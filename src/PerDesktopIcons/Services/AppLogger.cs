namespace PerDesktopIcons.Services;

/// <summary>
/// 轻量文件日志：写 %LOCALAPPDATA%\PerDesktopIcons\app.log。
/// 默认开启，由配置 EnableLog 控制；单文件超过 1MB 自动轮转为 .old，避免无限增长。
/// 日志失败一律静默，绝不影响主功能。
/// </summary>
public static class AppLogger
{
    private const long MaxLogBytes = 1024 * 1024;
    private const int RotateCheckInterval = 200;

    private static readonly object Sync = new();
    private static string? _logPath;
    private static bool _enabled = true;
    private static int _writesSinceCheck;
    private static long _lastChainCheckTicks;
    private static bool _chainFree = true;

    /// <summary>初始化日志目录和开关。</summary>
    public static void Initialize(string configDirectory, bool enabled)
    {
        lock (Sync)
        {
            _logPath = null;
            _enabled = enabled;
            _writesSinceCheck = 0;
            try
            {
                // 日志在管理员进程中写入：配置目录若是目录联接，写日志会顺着链接落到目录外。
                if (!IconFileMover.IsPathChainFreeOfLinks(configDirectory))
                {
                    _enabled = false;
                    return;
                }
                Directory.CreateDirectory(configDirectory);
                _logPath = Path.Combine(configDirectory, "app.log");
                _chainFree = true;
                _lastChainCheckTicks = Environment.TickCount64;
                RotateIfOversizedLocked();
            }
            catch { _logPath = null; /* 日志初始化失败不影响程序 */ }
        }
    }

    /// <summary>运行时开关（设置窗口切换后调用）。</summary>
    public static void SetEnabled(bool enabled) => _enabled = enabled;

    public static void Log(string message)
    {
        if (!_enabled || string.IsNullOrEmpty(_logPath))
        {
            return;
        }
        try
        {
            lock (Sync)
            {
                if (string.IsNullOrEmpty(_logPath))
                {
                    return;
                }
                // 运行期间配置目录或 app.log 被替换成链接时直接停止写入，不跟随链接写到目录外。
                // 日志是高频路径，逐级 GetFileAttributes 的路径链校验每秒最多执行一次，避免每条日志都产生一串系统调用。
                var now = Environment.TickCount64;
                if (now - _lastChainCheckTicks >= 1000)
                {
                    _chainFree = IconFileMover.IsPathChainFreeOfLinks(_logPath);
                    _lastChainCheckTicks = now;
                }
                if (!_chainFree)
                {
                    return;
                }
                if (++_writesSinceCheck >= RotateCheckInterval)
                {
                    _writesSinceCheck = 0;
                    RotateIfOversizedLocked();
                }
                File.AppendAllText(_logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}\n");
            }
        }
        catch { /* 写日志失败静默 */ }
    }

    private static void RotateIfOversizedLocked()
    {
        if (string.IsNullOrEmpty(_logPath) || !File.Exists(_logPath))
        {
            return;
        }
        if (new FileInfo(_logPath).Length > MaxLogBytes)
        {
            var old = _logPath + ".old";
            File.Move(_logPath, old, overwrite: true);
        }
    }

    public static void Info(string message) => Log("[INFO] " + message);
    public static void Warn(string message) => Log("[WARN] " + message);
    public static void Error(string message) => Log("[ERROR] " + message);
}

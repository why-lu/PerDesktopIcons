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

    /// <summary>初始化日志目录和开关。</summary>
    public static void Initialize(string configDirectory, bool enabled)
    {
        lock (Sync)
        {
            _logPath = Path.Combine(configDirectory, "app.log");
            _enabled = enabled;
            _writesSinceCheck = 0;
            try
            {
                Directory.CreateDirectory(configDirectory);
                RotateIfOversizedLocked();
            }
            catch { /* 日志初始化失败不影响程序 */ }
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

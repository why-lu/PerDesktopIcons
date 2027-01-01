using System.Text.Json;

namespace PerDesktopIcons.Services;

/// <summary>
/// 会话日志：记录程序是否正常运行、以及桌面切换进行到哪一步。
/// 用途：进程被强制结束（任务管理器/崩溃）时 Dispose 不会执行，
/// 下次启动读取日志即可判断异常退出，并把图标从分组文件夹恢复到真实桌面。
/// </summary>
public sealed class SessionJournal
{
    private readonly string _path;
    private readonly object _ioLock = new();

    public SessionJournal(string configDirectory)
    {
        _path = Path.Combine(configDirectory, "session.json");
    }

    /// <summary>记录一次桌面切换的阶段。</summary>
    public enum Phase
    {
        Running = 0,      // 稳定运行，图标在某个桌面
        SwitchingOut = 1, // 已把当前桌面图标移出，尚未移入目标桌面
        SwitchingIn = 2,  // 正在移入目标桌面
    }

    private sealed class State
    {
        public int Version { get; set; } = 1;
        public DateTime LastWriteUtc { get; set; }
        public string CurrentDesktopKey { get; set; } = string.Empty;
        public string TargetDesktopKey { get; set; } = string.Empty;
        public int PhaseValue { get; set; }
    }

    /// <summary>写入当前状态（原子替换，防止崩溃时截断）。</summary>
    public void Write(string currentKey, string targetKey, Phase phase)
    {
        lock (_ioLock)
        {
            try
            {
                if (!IconFileMover.IsPathChainFreeOfLinks(_path))
                {
                    AppLogger.Warn("会话日志路径含目录链接，已拒绝写入。");
                    return;
                }
                var state = new State
                {
                    LastWriteUtc = DateTime.UtcNow,
                    CurrentDesktopKey = currentKey,
                    TargetDesktopKey = targetKey,
                    PhaseValue = (int)phase,
                };
                AtomicFileStore.WriteAllTextAtomic(_path, JsonSerializer.Serialize(state));
            }
            catch (Exception ex)
            {
                AppLogger.Info($"写会话日志失败：{ex.Message}");
            }
        }
    }

    /// <summary>
    /// 读取上次的状态，判断是否为异常退出。
    /// 返回 null 表示首次运行或日志损坏。
    /// </summary>
    public (string CurrentKey, string TargetKey, Phase Phase, DateTime LastWrite)? Read()
    {
        lock (_ioLock)
        {
            try
            {
                if (!IconFileMover.IsPathChainFreeOfLinks(_path))
                {
                    AppLogger.Warn("会话日志路径含目录链接，已拒绝读取。");
                    return null;
                }
                if (!File.Exists(_path))
                {
                    return null;
                }
                var state = JsonSerializer.Deserialize<State>(File.ReadAllText(_path));
                if (state is null)
                {
                    return null;
                }
                return (state.CurrentDesktopKey, state.TargetDesktopKey,
                    (Phase)state.PhaseValue, state.LastWriteUtc);
            }
            catch (JsonException ex)
            {
                // 会话日志损坏时先留一份 .corrupt 备份，后续写入会覆盖原文件
                var backup = AtomicFileStore.BackupCorruptFile(_path);
                AppLogger.Warn(backup is null
                    ? $"读会话日志失败（JSON 损坏，且备份失败）：{ex.Message}"
                    : $"读会话日志失败（JSON 损坏），已备份至 {Path.GetFileName(backup)}：{ex.Message}");
                return null;
            }
            catch (Exception ex)
            {
                AppLogger.Info($"读会话日志失败：{ex.Message}");
                return null;
            }
        }
    }

    /// <summary>正常退出时清除日志（表示无需恢复）。</summary>
    public void Clear()
    {
        lock (_ioLock)
        {
            try
            {
                if (!IconFileMover.IsPathChainFreeOfLinks(_path))
                {
                    return;
                }
                if (File.Exists(_path)) File.Delete(_path);
            }
            catch (Exception ex)
            {
                AppLogger.Info($"清除会话日志失败：{ex.Message}");
            }
        }
    }
}

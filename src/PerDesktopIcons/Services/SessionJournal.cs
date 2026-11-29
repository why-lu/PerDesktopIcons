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

    /// <summary>写入当前状态。</summary>
    public void Write(string currentKey, string targetKey, Phase phase)
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var state = new State
            {
                LastWriteUtc = DateTime.UtcNow,
                CurrentDesktopKey = currentKey,
                TargetDesktopKey = targetKey,
                PhaseValue = (int)phase,
            };
            File.WriteAllText(_path, JsonSerializer.Serialize(state));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"写会话日志失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 读取上次的状态，判断是否为异常退出。
    /// 返回 null 表示首次运行或日志损坏。
    /// </summary>
    public (string CurrentKey, string TargetKey, Phase Phase, DateTime LastWrite)? Read()
    {
        try
        {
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
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"读会话日志失败：{ex.Message}");
            return null;
        }
    }

    /// <summary>正常退出时清除日志（表示无需恢复）。</summary>
    public void Clear()
    {
        try
        {
            if (File.Exists(_path)) File.Delete(_path);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"清除会话日志失败：{ex.Message}");
        }
    }
}

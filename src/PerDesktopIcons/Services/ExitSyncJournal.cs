using System.Text.Json;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// 退出同步清单：记录正常退出时临时复制到系统桌面的其他桌面图标。
/// 下次启动时先按清单回收这些副本（恢复到退出前各桌面的图标分配），
/// 并把用户退出后新加或修改过的文件保留下来，避免误删新文件。
/// </summary>
public sealed class ExitSyncJournal
{
    private readonly string _path;
    private readonly object _ioLock = new();

    public ExitSyncJournal(string configDirectory)
    {
        _path = Path.Combine(configDirectory, "exit-sync.json");
    }

    private sealed class State
    {
        public int Version { get; set; } = 1;
        public DateTime LastWriteUtc { get; set; }
        public List<ExitSyncEntry> Entries { get; set; } = new();
    }

    /// <summary>写入待回收清单（原子替换）。失败返回 false，调用方应放弃本轮退出同步。</summary>
    public bool Write(IReadOnlyList<ExitSyncEntry> entries)
    {
        lock (_ioLock)
        {
            try
            {
                if (!IconFileMover.IsPathChainFreeOfLinks(_path))
                {
                    AppLogger.Warn("退出同步清单路径含目录链接，已拒绝写入。");
                    return false;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var state = new State
                {
                    LastWriteUtc = DateTime.UtcNow,
                    Entries = entries.ToList(),
                };
                AtomicFileStore.WriteAllTextAtomic(_path, JsonSerializer.Serialize(state));
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"写退出同步清单失败：{ex.Message}");
                return false;
            }
        }
    }

    /// <summary>读取上次退出留下的待回收清单；文件不存在或损坏时返回空列表。</summary>
    public IReadOnlyList<ExitSyncEntry> Read()
    {
        lock (_ioLock)
        {
            try
            {
                if (!IconFileMover.IsPathChainFreeOfLinks(_path))
                {
                    AppLogger.Warn("退出同步清单路径含目录链接，已拒绝读取。");
                    return Array.Empty<ExitSyncEntry>();
                }
                if (!File.Exists(_path))
                {
                    return Array.Empty<ExitSyncEntry>();
                }
                var state = JsonSerializer.Deserialize<State>(File.ReadAllText(_path));
                return state?.Entries?.Where(e => e is not null).ToList() ?? (IReadOnlyList<ExitSyncEntry>)Array.Empty<ExitSyncEntry>();
            }
            catch (JsonException ex)
            {
                // 清单损坏时先保留 .corrupt 备份再按无清单处理，避免本次退出直接覆盖掉可人工排查的原记录
                var backup = AtomicFileStore.BackupCorruptFile(_path);
                AppLogger.Warn(backup is null
                    ? $"读退出同步清单失败（JSON 损坏，且备份失败），按无清单处理：{ex.Message}"
                    : $"读退出同步清单失败（JSON 损坏），已备份至 {Path.GetFileName(backup)}，按无清单处理：{ex.Message}");
                return Array.Empty<ExitSyncEntry>();
            }
            catch (Exception ex)
            {
                AppLogger.Info($"读退出同步清单失败（按无清单处理）：{ex.Message}");
                return Array.Empty<ExitSyncEntry>();
            }
        }
    }

    /// <summary>清单处理完毕后清除，避免重复回收。</summary>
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
                AppLogger.Info($"清除退出同步清单失败：{ex.Message}");
            }
        }
    }
}

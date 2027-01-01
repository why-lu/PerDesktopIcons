using System.Text.Json;
using System.Text.Json.Serialization;
using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// 把配置保存到 %LOCALAPPDATA%\PerDesktopIcons\config.json。
/// 未打包应用不使用注册表/应用容器，直接读写用户目录。
/// </summary>
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly object _ioLock = new();
    private bool _loadFailedDueToIo;

    public string ConfigDirectory { get; }

    public string ConfigPath => Path.Combine(ConfigDirectory, "config.json");

    public AppConfig Current { get; private set; } = new();

    public ConfigService()
        : this(null)
    {
    }

    public ConfigService(string? configDirectory)
    {
        if (string.IsNullOrWhiteSpace(configDirectory))
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            ConfigDirectory = Path.Combine(local, "PerDesktopIcons");
        }
        else
        {
            ConfigDirectory = Path.GetFullPath(configDirectory);
        }
    }

    public void Load()
    {
        lock (_ioLock)
        {
            _loadFailedDueToIo = false;
            // 配置目录或 config.json 被替换为目录联接/符号链接时拒绝读取/写入，避免高权限进程读写目录外文件。
            if (!IconFileMover.IsPathChainFreeOfLinks(ConfigDirectory) ||
                !IconFileMover.IsPathChainFreeOfLinks(ConfigPath))
            {
                Current = new AppConfig();
                Current.NormalizeDictionaries();
                return;
            }
            try
            {
                Directory.CreateDirectory(ConfigDirectory);
                if (File.Exists(ConfigPath))
                {
                    // 杀毒/索引器可能短暂占用配置文件：先退避重试读取，避免一次瞬时 IO 失败就把配置重置成默认值。
                    string? json = null;
                    Exception? lastError = null;
                    for (var attempt = 0; attempt < 5 && json is null; attempt++)
                    {
                        try
                        {
                            json = File.ReadAllText(ConfigPath);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            lastError = ex;
                            if (attempt < 4)
                            {
                                Thread.Sleep(80 * (attempt + 1));
                            }
                        }
                    }
                    if (json is null)
                    {
                        throw lastError ?? new IOException("无法读取配置文件");
                    }
                    Current = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
                }
                else
                {
                    Current = new AppConfig();
                }
            }
            catch (JsonException ex)
            {
                var backup = AtomicFileStore.BackupCorruptFile(ConfigPath);
                AppLogger.Error($"读取配置失败（原文件已备份至 {backup ?? "无"}），使用默认配置：{ex.Message}");
                Current = new AppConfig();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 文件被长期占用/无权限时不能把默认配置写回覆盖原配置，本次会话只读内存默认值并在 Save 时拒绝落盘。
                _loadFailedDueToIo = true;
                AppLogger.Error($"读取配置失败（文件被占用或无权访问），本次会话暂用默认配置且不写回，避免覆盖原配置：{ex.Message}");
                Current = new AppConfig();
            }
            catch (Exception ex)
            {
                var backup = AtomicFileStore.BackupCorruptFile(ConfigPath);
                AppLogger.Error($"读取配置失败（原文件已备份至 {backup ?? "无"}），使用默认配置：{ex.Message}");
                Current = new AppConfig();
            }

            Current.NormalizeDictionaries();
            if (Current.IconSize < 32 || Current.IconSize > 96)
            {
                Current.IconSize = 48;
            }
        }
    }

    public void Save()
    {
        lock (_ioLock)
        {
            if (_loadFailedDueToIo && File.Exists(ConfigPath))
            {
                AppLogger.Error("配置此前因读取失败未能加载，已跳过保存以避免覆盖原配置文件。");
                return;
            }
            if (!IconFileMover.IsPathChainFreeOfLinks(ConfigDirectory) ||
                !IconFileMover.IsPathChainFreeOfLinks(ConfigPath))
            {
                AppLogger.Error("配置目录或配置文件含目录链接，已拒绝保存配置。");
                return;
            }
            try
            {
                Directory.CreateDirectory(ConfigDirectory);
                var json = SerializeCurrent();
                AtomicFileStore.WriteAllTextAtomic(ConfigPath, json);
                _loadFailedDueToIo = false;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"保存配置失败：{ex.Message}");
            }
        }
    }

    /// <summary>
    /// 线程安全地序列化当前配置快照：图标服务在后台线程生成恢复快照时会调用它，
    /// 同时 UI 线程可能正在修改壁纸/热键等字典，JsonSerializer 枚举被并发修改的字典会抛
    /// InvalidOperationException，这里短暂重试避免把整次备份或保存误判为失败。
    /// </summary>
    public string SerializeCurrent()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return JsonSerializer.Serialize(Current, JsonOptions);
            }
            catch (InvalidOperationException) when (attempt < 9)
            {
                Thread.Sleep(20);
            }
        }
    }

    public List<DesktopIcon> GetIcons(string desktopKey)
    {
        if (!Current.Desktops.TryGetValue(desktopKey, out var list))
        {
            list = new List<DesktopIcon>();
            Current.Desktops[desktopKey] = list;
        }
        return list;
    }
}

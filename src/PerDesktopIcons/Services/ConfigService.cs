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

    public string ConfigDirectory { get; }

    public string ConfigPath => Path.Combine(ConfigDirectory, "config.json");

    public AppConfig Current { get; private set; } = new();

    public ConfigService()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        ConfigDirectory = Path.Combine(local, "PerDesktopIcons");
    }

    public void Load()
    {
        lock (_ioLock)
        {
            try
            {
                Directory.CreateDirectory(ConfigDirectory);
                if (File.Exists(ConfigPath))
                {
                    // 杀毒/索引器可能短暂占用配置文件：先重试读取，避免一次瞬时 IO 失败就把配置重置成默认值。
                    string? json = null;
                    Exception? lastError = null;
                    for (var attempt = 0; attempt < 3 && json is null; attempt++)
                    {
                        try
                        {
                            json = File.ReadAllText(ConfigPath);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            lastError = ex;
                            Thread.Sleep(50);
                        }
                    }
                    if (json is null)
                    {
                        throw lastError ?? new IOException("无法读取配置文件");
                    }
                    Current = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
                }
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
            try
            {
                Directory.CreateDirectory(ConfigDirectory);
                string? json = null;
                // 图标操作在后台线程保存时，UI 线程可能同时修改壁纸/热键等字典；
                // JsonSerializer 枚举被并发修改的字典会抛 InvalidOperationException，
                // 这里短暂重试几次，避免整次保存静默失败导致设置丢失。
                for (var attempt = 0; attempt < 5 && json is null; attempt++)
                {
                    try
                    {
                        json = JsonSerializer.Serialize(Current, JsonOptions);
                    }
                    catch (InvalidOperationException) when (attempt < 4)
                    {
                        Thread.Sleep(15);
                    }
                }
                AtomicFileStore.WriteAllTextAtomic(ConfigPath, json!);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"保存配置失败：{ex.Message}");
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

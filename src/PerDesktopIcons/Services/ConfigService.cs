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
                    var json = File.ReadAllText(ConfigPath);
                    Current = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
                }
            }
            catch (Exception ex)
            {
                var backup = AtomicFileStore.BackupCorruptFile(ConfigPath);
                AppLogger.Error($"读取配置失败（原文件已备份至 {backup ?? "无"}），使用默认配置：{ex.Message}");
                Current = new AppConfig();
            }

            Current.Desktops ??= new Dictionary<string, List<DesktopIcon>>();
            Current.Hotkeys ??= new Dictionary<string, int>();
            Current.DesktopIconSets ??= new Dictionary<string, List<string>>();
            Current.PublicDesktopIconSets ??= new Dictionary<string, List<string>>();
            Current.IconPositions ??= new Dictionary<string, Dictionary<string, IconPosition>>();
            Current.IconPositionsByDisplay ??= new Dictionary<string, Dictionary<string, Dictionary<string, IconPosition>>>();
            Current.IconSlots ??= new Dictionary<string, Dictionary<string, int>>();
            Current.VirtualItemPositions ??= new Dictionary<string, IconPosition>();
            Current.DesktopWallpapers ??= new Dictionary<string, string>();
            Current.DesktopWeWallpapers ??= new Dictionary<string, string>();
            Current.DesktopLivelyWallpapers ??= new Dictionary<string, string>();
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
                var json = JsonSerializer.Serialize(Current, JsonOptions);
                AtomicFileStore.WriteAllTextAtomic(ConfigPath, json);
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

using PerDesktopIcons.Models;

namespace PerDesktopIcons.Services;

/// <summary>
/// A2 模式：把图标文件按虚拟桌面分组存放，切换桌面时在真实桌面与分组文件夹之间移动，
/// 并用 IFolderView 保存/还原每个图标的位置。只管理用户桌面，公共桌面不动。
/// </summary>
public sealed class DesktopIconSyncService : IDisposable
{
    private static readonly string StoreRoot = @"D:\PerDesktopIcons\DesktopIcons";

    private readonly ConfigService _config;
    private readonly DesktopService _desktops;
    private readonly DesktopIconLayout _layout = new();
    private string _currentKey = string.Empty;
    private bool _disposed;
    private readonly object _sync = new();
    private Timer? _positionTimer;
    private bool _switching;

    public string UserDesktop { get; }

    public DesktopIconSyncService(ConfigService config, DesktopService desktops)
    {
        _config = config;
        _desktops = desktops;
        UserDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        Directory.CreateDirectory(StoreRoot);

        _currentKey = _desktops.CurrentKey;
        if (!_config.Current.DesktopIconSets.ContainsKey(_currentKey))
        {
            _config.Current.DesktopIconSets[_currentKey] = ScanCurrentDesktop();
            if (string.IsNullOrEmpty(_config.Current.BaselineDesktopKey))
            {
                _config.Current.BaselineDesktopKey = _currentKey;
            }
            _config.Save();
        }

        EnsureFolder(_currentKey);
        _positionTimer = new Timer(_ => TimerTick(), null,
            TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
        _desktops.CurrentChanged += OnDesktopChanged;

        // 启动时把桌面上现有的全部图标（含用户此前直接加入的）纳入当前桌面。
        AdoptNewDesktopFiles();
    }

    private void TimerTick()
    {
        // 先登记新出现的桌面文件，再保存位置；切换过程中跳过，避免归属到错误桌面。
        AdoptNewDesktopFiles();
        CapturePositionsIfChanged();
    }

    /// <summary>
    /// 用户直接在桌面新建/拖入的文件此前不属于任何桌面，切换时不会被移走，
    /// 导致"每个桌面都能看到"。这里定期把它们归属到当前桌面并记下位置。
    /// </summary>
    private void AdoptNewDesktopFiles()
    {
        if (_disposed || _switching)
        {
            return;
        }
        try
        {
            lock (_sync)
            {
                // 已管理的范围 = 各桌面清单 + 分组文件夹里的实际文件（防止崩溃遗留被重复认领）。
                var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var list in _config.Current.DesktopIconSets.Values)
                {
                    foreach (var name in list)
                    {
                        known.Add(name);
                    }
                }
                try
                {
                    foreach (var folder in Directory.EnumerateDirectories(StoreRoot))
                    {
                        foreach (var file in Directory.EnumerateFiles(folder))
                        {
                            known.Add(Path.GetFileName(file));
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"扫描分组文件夹失败：{ex.Message}");
                }

                var names = SetFor(_currentKey);
                if (!_config.Current.IconPositions.TryGetValue(_currentKey, out var positions))
                {
                    positions = new Dictionary<string, IconPosition>(StringComparer.OrdinalIgnoreCase);
                    _config.Current.IconPositions[_currentKey] = positions;
                }
                var layout = _layout.GetAll();
                var added = false;
                foreach (var name in ScanCurrentDesktop())
                {
                    if (known.Contains(name))
                    {
                        continue;
                    }
                    known.Add(name);
                    names.Add(name);
                    if (layout.TryGetValue(name, out var pt))
                    {
                        positions[name] = new IconPosition { X = pt.X, Y = pt.Y };
                    }
                    added = true;
                    System.Diagnostics.Debug.WriteLine($"纳入新桌面图标：{name} -> {_currentKey}");
                }
                if (added)
                {
                    // 若当前处于隐藏状态，新纳入的文件同样不应留在桌面。
                    if (!IsVisible)
                    {
                        MoveOut(_currentKey);
                    }
                    _config.Save();
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"纳入新桌面图标失败：{ex.Message}");
        }
    }

    /// <summary>定时捕获用户手工拖动后的位置，避免崩溃或异常退出时丢失顺序。</summary>
    private void CapturePositionsIfChanged()
    {
        if (_disposed)
        {
            return;
        }
        try
        {
            lock (_sync)
            {
                var key = _currentKey;
                if (!_config.Current.IconPositions.TryGetValue(key, out var saved))
                {
                    saved = new Dictionary<string, IconPosition>(StringComparer.OrdinalIgnoreCase);
                    _config.Current.IconPositions[key] = saved;
                }
                var current = _layout.GetAll();
                var changed = false;
                foreach (var name in SetFor(key))
                {
                    if (current.TryGetValue(name, out var pt) &&
                        (!saved.TryGetValue(name, out var old) || old.X != pt.X || old.Y != pt.Y))
                    {
                        saved[name] = new IconPosition { X = pt.X, Y = pt.Y };
                        changed = true;
                    }
                }
                if (changed)
                {
                    _config.Save();
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"自动保存图标位置失败：{ex.Message}");
        }
    }

    private List<string> ScanCurrentDesktop()
    {
        try
        {
            return Directory.GetFiles(UserDesktop)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrEmpty(name))
                .Where(name => !name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                .Where(name => !name.StartsWith("~$", StringComparison.Ordinal))
                .Cast<string>()
                .ToList();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"扫描桌面失败：{ex.Message}");
            return new List<string>();
        }
    }

    private void EnsureFolder(string key)
    {
        Directory.CreateDirectory(Path.Combine(StoreRoot, Sanitize(key)));
    }

    private static string Sanitize(string key)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(key.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private string FolderFor(string key) => Path.Combine(StoreRoot, Sanitize(key));

    private List<string> SetFor(string key)
    {
        if (!_config.Current.DesktopIconSets.TryGetValue(key, out var list))
        {
            list = new List<string>();
            _config.Current.DesktopIconSets[key] = list;
        }
        return list;
    }

    private void OnDesktopChanged(object? sender, EventArgs e)
    {
        var target = _desktops.CurrentKey;
        if (target == _currentKey)
        {
            return;
        }
        SwitchTo(target);
    }

    private void SavePositions(string key)
    {
        var current = _layout.GetAll();
        if (!_config.Current.IconPositions.TryGetValue(key, out var saved))
        {
            saved = new Dictionary<string, IconPosition>(StringComparer.OrdinalIgnoreCase);
            _config.Current.IconPositions[key] = saved;
        }
        foreach (var name in SetFor(key))
        {
            if (current.TryGetValue(name, out var pt))
            {
                saved[name] = new IconPosition { X = pt.X, Y = pt.Y };
            }
        }
    }

    private void MoveOut(string key)
    {
        var folder = FolderFor(key);
        foreach (var name in SetFor(key).ToList())
        {
            var src = Path.Combine(UserDesktop, name);
            var dst = Path.Combine(folder, name);
            try
            {
                if (File.Exists(src))
                {
                    if (File.Exists(dst))
                    {
                        File.Delete(dst);
                    }
                    File.Move(src, dst);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"移出桌面图标 {name} 失败：{ex.Message}");
            }
        }
    }

    private void MoveIn(string key)
    {
        var folder = FolderFor(key);
        foreach (var name in SetFor(key))
        {
            var src = Path.Combine(folder, name);
            var dst = Path.Combine(UserDesktop, name);
            try
            {
                if (File.Exists(src) && !File.Exists(dst))
                {
                    File.Move(src, dst);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"移入桌面图标 {name} 失败：{ex.Message}");
            }
        }
    }

    private void ApplyPositions(string key)
    {
        var names = SetFor(key);
        _config.Current.IconPositions.TryGetValue(key, out var saved);
        for (var i = 0; i < names.Count; i++)
        {
            var name = names[i];
            int x, y;
            if (saved is not null && saved.TryGetValue(name, out var p))
            {
                x = p.X;
                y = p.Y;
            }
            else
            {
                x = 24 + (i % 8) * 96;
                y = 24 + (i / 8) * 112;
            }
            _layout.SetPosition(name, x, y);
        }
    }

    private async void SwitchTo(string targetKey)
    {
        if (_disposed || targetKey == _currentKey || _switching)
        {
            return;
        }
        // 切换前最后登记一次，避免刚加入的文件来不及被定时器认领。
        AdoptNewDesktopFiles();
        _switching = true;

        try
        {
            SavePositions(_currentKey);
            MoveOut(_currentKey);
            EnsureFolder(targetKey);
            SetFor(targetKey);
            if (IsVisible)
            {
                MoveIn(targetKey);
            }
            DesktopIconLayout.Refresh();
            await Task.Delay(700); // 等 Explorer 建立新的桌面项
            if (IsVisible)
            {
                ApplyPositions(targetKey);
            }
            _currentKey = targetKey;
            _config.Save();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"切换桌面图标失败：{ex.Message}");
        }
        finally
        {
            _switching = false;
        }
    }

    public IReadOnlyList<string> GetCurrentFiles() => SetFor(_currentKey).AsReadOnly();

    public async Task AddIconAsync(string sourcePath)
    {
        if (!File.Exists(sourcePath))
        {
            return;
        }

        var folder = FolderFor(_currentKey);
        Directory.CreateDirectory(folder);
        var names = SetFor(_currentKey);
        var ext = Path.GetExtension(sourcePath);
        var baseName = Path.GetFileNameWithoutExtension(sourcePath);
        var fileName = $"{baseName}{ext}";
        var index = 1;
        while (names.Contains(fileName) || File.Exists(Path.Combine(folder, fileName)) || File.Exists(Path.Combine(UserDesktop, fileName)))
        {
            fileName = $"{baseName} ({++index}){ext}";
        }

        var stored = Path.Combine(folder, fileName);
        try
        {
            if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                CreateShortcut(stored, sourcePath);
            }
            else
            {
                File.Copy(sourcePath, stored);
            }
            names.Add(fileName);
            File.Copy(stored, Path.Combine(UserDesktop, fileName), true);
            DesktopIconLayout.Refresh();
            await Task.Delay(500);
            _layout.SetPosition(fileName, 24 + ((names.Count - 1) % 8) * 96, 24 + ((names.Count - 1) / 8) * 112);
            _config.Save();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"添加图标失败：{ex.Message}");
        }
    }

    private static void CreateShortcut(string shortcutPath, string targetPath)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("无法创建 WScript.Shell 实例。");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = targetPath;
        shortcut.WorkingDirectory = Path.GetDirectoryName(targetPath) ?? string.Empty;
        shortcut.IconLocation = $"{targetPath},0";
        shortcut.Save();
    }

    public void RemoveIcon(string fileName)
    {
        var names = SetFor(_currentKey);
        if (!names.Remove(fileName))
        {
            return;
        }
        try
        {
            var onDesktop = Path.Combine(UserDesktop, fileName);
            var inStore = Path.Combine(FolderFor(_currentKey), fileName);
            if (File.Exists(onDesktop))
            {
                File.Delete(onDesktop);
            }
            if (File.Exists(inStore))
            {
                File.Delete(inStore);
            }
            if (_config.Current.IconPositions.TryGetValue(_currentKey, out var saved))
            {
                saved.Remove(fileName);
            }
            DesktopIconLayout.Refresh();
            _config.Save();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"删除图标失败：{ex.Message}");
        }
    }

    public void MoveIcon(int oldIndex, int newIndex)
    {
        var names = SetFor(_currentKey);
        if (oldIndex < 0 || newIndex < 0 || oldIndex >= names.Count || newIndex >= names.Count)
        {
            return;
        }
        var name = names[oldIndex];
        names.RemoveAt(oldIndex);
        names.Insert(newIndex, name);
        _config.Save();
        DesktopIconLayout.Refresh();
        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            ApplyPositions(_currentKey);
        });
    }

    public bool IsVisible { get; private set; } = true;

    public async void SetVisible(bool visible)
    {
        if (visible == IsVisible)
        {
            return;
        }
        if (visible)
        {
            MoveIn(_currentKey);
        }
        else
        {
            SavePositions(_currentKey);
            MoveOut(_currentKey);
        }
        IsVisible = visible;
        DesktopIconLayout.Refresh();
        if (visible)
        {
            await Task.Delay(600);
            ApplyPositions(_currentKey);
        }
        _config.Save();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _positionTimer?.Dispose();
        _desktops.CurrentChanged -= OnDesktopChanged;

        var baseline = _config.Current.BaselineDesktopKey;
        if (!string.IsNullOrEmpty(baseline))
        {
            // 退出时无条件恢复初始桌面：即使当前就是初始桌面，
            // 用户可能按过 Ctrl+Alt+S 把图标隐藏（文件已移出），也必须放回去。
            if (baseline != _currentKey)
            {
                SavePositions(_currentKey);
                MoveOut(_currentKey);
                _currentKey = baseline;
            }
            EnsureFolder(baseline);
            SetFor(baseline);
            MoveIn(baseline);
            DesktopIconLayout.Refresh();
        }
        SavePositions(_currentKey);
        _config.Save();
    }
}

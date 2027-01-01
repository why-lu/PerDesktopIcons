using PerDesktopIcons.Models;
using PerDesktopIcons.Services;
using Xunit;

namespace PerDesktopIcons.Tests;

/// <summary>
/// P0/P1 新增基础设施单元测试：原子写入与损坏备份、同盘路径解析、虚拟项 CLSID 识别、
/// 以及快速连切桌面时的防丢目标与取消合并行为。
/// </summary>
public sealed class ReliabilityAndSwitchTests
{
    [Fact]
    public void AtomicFileStore_WriteAndBackupCorrupt_WorksWithoutTempLeftover()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pdi-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var target = Path.Combine(dir, "config.json");
            AtomicFileStore.WriteAllTextAtomic(target, "{\"ok\":1}");
            Assert.Equal("{\"ok\":1}", File.ReadAllText(target));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));

            // 覆盖更新
            AtomicFileStore.WriteAllTextAtomic(target, "{\"ok\":2}");
            Assert.Equal("{\"ok\":2}", File.ReadAllText(target));

            // 损坏备份保留原内容
            var backup = AtomicFileStore.BackupCorruptFile(target);
            Assert.NotNull(backup);
            Assert.True(File.Exists(backup));
            Assert.Equal("{\"ok\":2}", File.ReadAllText(backup!));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void AppPaths_ResolveDesktopIconsRoot_StaysOnSameDriveAsDesktop()
    {
        // 典型场景：桌面和 LocalAppData 在 C 盘，exe 解压在 D 盘 -> 放 C 盘 LocalAppData 实现同卷原子移动
        var cDesktop = AppPaths.ResolveDesktopIconsRoot(
            @"C:\Users\Alice\Desktop",
            @"C:\Users\Alice\AppData\Local",
            @"D:\Tools\PerDesktopIcons\");
        Assert.Equal(@"C:\Users\Alice\AppData\Local\PerDesktopIcons\DesktopIcons", cDesktop);

        // 用户把桌面重定向到了 E 盘 -> 放 E 盘根数据目录，仍与桌面同卷
        var eDesktop = AppPaths.ResolveDesktopIconsRoot(
            @"E:\MyDesktop",
            @"C:\Users\Alice\AppData\Local",
            @"D:\Tools\PerDesktopIcons\");
        Assert.Equal(@"E:\PerDesktopIcons\DesktopIcons", eDesktop);
    }

    [Theory]
    [InlineData("::{645FF040-5081-101B-9F08-00AA002F954E}", true)]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", true)]
    [InlineData(@"C:\Users\Alice\Desktop\demo.lnk", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IconLayoutMath_IsVirtualParsingName_DetectsClsidPaths(string? parsingName, bool expected)
    {
        Assert.Equal(expected, IconLayoutMath.IsVirtualParsingName(parsingName));
    }

    [Fact]
    public async Task DesktopSwitchQueue_RapidSwitches_CancelsStaleWaitAndLandsOnLatestTarget()
    {
        using var queue = new DesktopSwitchQueue();
        var startedFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstWasCanceled = false;
        var executed = new List<string>();

        var t1 = queue.EnqueueAsync("desktop-1", async (target, ct) =>
        {
            executed.Add(target);
            startedFirst.TrySetResult();
            try
            {
                await Task.Delay(5000, ct);
            }
            catch (OperationCanceledException)
            {
                firstWasCanceled = true;
            }
        });

        await startedFirst.Task;

        // 在 desktop-1 尚未结束位置等待时快速连切 desktop-2 -> desktop-3
        var t2 = queue.EnqueueAsync("desktop-2", (target, _) =>
        {
            executed.Add(target);
            return Task.CompletedTask;
        });
        var t3 = queue.EnqueueAsync("desktop-3", (target, _) =>
        {
            executed.Add(target);
            return Task.CompletedTask;
        });

        await Task.WhenAll(t1, t2, t3);

        Assert.True(firstWasCanceled);
        Assert.Equal("desktop-3", executed[^1]);
    }

    [Theory]
    [InlineData("desktop.ini", true)]
    [InlineData("Thumbs.db", true)]
    [InlineData("~$报告.docx", true)]
    [InlineData("未确认 811321.crdownload", true)]
    [InlineData("archive.zip.part", true)]
    [InlineData("download.tmp", true)]
    [InlineData("movie.mp4.!qb", true)]
    [InlineData("Google Chrome.lnk", false)]
    [InlineData("实验报告.docx", false)]
    public void IconSyncMath_IsIgnoredDesktopFile_FiltersTempDownloads(string fileName, bool expected)
    {
        Assert.Equal(expected, IconSyncMath.IsIgnoredDesktopFile(fileName));
    }

    [Theory]
    [InlineData(@"C:\Users\Alice\OneDrive\Desktop", true)]
    [InlineData(@"C:\Users\Alice\OneDrive - Contoso\Desktop", true)]
    [InlineData(@"C:\Users\Alice\Desktop", false)]
    [InlineData(@"D:\Desktop", false)]
    [InlineData("", false)]
    public void IconSyncMath_IsOneDrivePath_DetectsSyncedDesktop(string path, bool expected)
    {
        Assert.Equal(expected, IconSyncMath.IsOneDrivePath(path));
    }

    [Theory]
    [InlineData(1920, 1080, 1, "1920x1080@1")]
    [InlineData(3840, 1080, 2, "3840x1080@2")]
    [InlineData(0, 0, 0, "default")]
    public void IconLayoutMath_BuildDisplaySignature_FormatsCleanly(int w, int h, int monitors, string expected)
    {
        Assert.Equal(expected, IconLayoutMath.BuildDisplaySignature(w, h, monitors));
    }

    [Fact]
    public async Task DesktopSwitchQueue_DisposeWhileSwitching_CancelsCleanlyWithoutObjectDisposedException()
    {
        var queue = new DesktopSwitchQueue();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = false;

        var switchTask = queue.EnqueueAsync("desktop-1", async (_, ct) =>
        {
            entered.TrySetResult();
            try
            {
                await Task.Delay(5000, ct);
            }
            catch (OperationCanceledException)
            {
                canceled = true;
            }
        });

        await entered.Task;
        queue.Dispose();

        // Dispose 期间不得向在途切换抛出 ObjectDisposedException，且 WaitForIdle 应等待其收尾
        Assert.True(queue.WaitForIdle(TimeSpan.FromSeconds(2)));
        await switchTask;
        Assert.True(canceled);
        Assert.False(queue.IsSwitching);
    }

    [Fact]
    public void AppConfig_NormalizeDictionaries_RemovesUnsafeIconPaths()
    {
        const string json = "{\"DesktopIconSets\":{\"DesktopA\":[\"safe.lnk\",\"../escape.lnk\"]},\"PublicDesktopIconSets\":{\"DesktopA\":[\"public.lnk\",\"..\\\\escape.lnk\"]}}";

        var cfg = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(json)!;
        cfg.NormalizeDictionaries();

        Assert.Equal(new[] { "safe.lnk" }, cfg.DesktopIconSets["desktopa"]);
        Assert.Equal(new[] { "public.lnk" }, cfg.PublicDesktopIconSets["desktopa"]);
    }

    [Fact]
    public void AppConfig_NormalizeDictionaries_RestoresCaseInsensitiveLookupsAfterJsonDeserialization()
    {
        const string json = """
        {
          "DesktopIconSets": { "DesktopA": ["Chrome.lnk"] },
          "PublicDesktopIconSets": { "DesktopA": ["Edge.lnk"] },
          "IconSlots": { "DesktopA": { "Chrome.lnk": 0 } },
          "IconPositions": { "DesktopA": { "Chrome.lnk": { "X": 24, "Y": 24 } } },
          "IconPositionsByDisplay": {
            "1920x1080@1": {
              "DesktopA": { "Chrome.lnk": { "X": 120, "Y": 24 } }
            }
          },
          "VirtualItemPositions": { "\u0001V|::{645FF040-5081-101B-9F08-00AA002F954E}": { "X": 24, "Y": 136 } },
          "DesktopWallpapers": { "DesktopA": "C:\\wall.jpg" },
          "DesktopWeWallpapers": { "DesktopA": "D:\\we\\scene.pkg" },
          "DesktopLivelyWallpapers": { "DesktopA": "D:\\lively\\wp" },
          "Hotkeys": { "Desktop1": 49 }
        }
        """;

        var cfg = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(json)!;
        cfg.NormalizeDictionaries();

        Assert.True(cfg.DesktopIconSets.ContainsKey("desktopa"));
        Assert.True(cfg.PublicDesktopIconSets.ContainsKey("DESKTOPA"));
        Assert.Equal(0, cfg.IconSlots["desktopa"]["chrome.lnk"]);
        Assert.Equal(24, cfg.IconPositions["desktopa"]["CHROME.LNK"].X);
        Assert.Equal(120, cfg.IconPositionsByDisplay["1920X1080@1"]["desktopa"]["chrome.lnk"].X);
        Assert.True(cfg.VirtualItemPositions.ContainsKey("\u0001v|::{645ff040-5081-101b-9f08-00aa002f954e}"));
        Assert.Equal("C:\\wall.jpg", cfg.DesktopWallpapers["desktopa"]);
        Assert.Equal("D:\\we\\scene.pkg", cfg.DesktopWeWallpapers["desktopa"]);
        Assert.Equal("D:\\lively\\wp", cfg.DesktopLivelyWallpapers["desktopa"]);
        Assert.Equal(49, cfg.Hotkeys["desktop1"]);
    }

    [Fact]
    public async Task AtomicFileStore_RetriesReplaceWhenDestinationTemporarilyLocked()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pdi-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var target = Path.Combine(dir, "config.json");
            AtomicFileStore.WriteAllTextAtomic(target, "old");
            var writeTask = Task.Run(() => AtomicFileStore.WriteAllTextAtomic(target, "new-content"));
            using (File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                // 目标被短暂占用（未共享删除）时原子替换会失败，占用释放后重试应成功
                await Task.Delay(60);
            }
            await writeTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("new-content", File.ReadAllText(target));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void AppConfig_NormalizeDictionaries_DropsNullIconPositionsAndLists()
    {
        var json = """
        {"Desktops":{"k":null},
         "IconPositions":{"k":{"a":null,"b":{"X":1,"Y":2}}},
         "IconPositionsByDisplay":{"d":{"k":{"a":null,"b":{"X":3,"Y":4}}}},
         "VirtualItemPositions":{"\u0001V|x":null,"\u0001V|y":{"X":5,"Y":6}}}
        """;
        var config = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(json)!;
        config.NormalizeDictionaries();

        Assert.Empty(config.Desktops["k"]);
        Assert.False(config.IconPositions["k"].ContainsKey("a"));
        Assert.True(config.IconPositions["k"].ContainsKey("b"));
        Assert.False(config.IconPositionsByDisplay["d"]["k"].ContainsKey("a"));
        Assert.True(config.IconPositionsByDisplay["d"]["k"].ContainsKey("b"));
        Assert.False(config.VirtualItemPositions.ContainsKey("\u0001V|x"));
        Assert.True(config.VirtualItemPositions.ContainsKey("\u0001V|y"));
    }

    [Fact]
    public void AppConfig_NormalizeDictionaries_SanitizesNullWallpaperStrings()
    {
        const string json = """
        {
          "AppTheme": null,
          "AppLanguage": null,
          "BaselineDesktopKey": null,
          "OriginalWallpaper": null,
          "DesktopWallpapers": { "bad": null, "blank": "   ", "ok": "C:\\wall.jpg" },
          "DesktopWeWallpapers": { "bad": null },
          "DesktopLivelyWallpapers": { "bad": "" },
          "DesktopFrameRustWallpapers": { "bad": null }
        }
        """;
        var config = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(json)!;
        config.NormalizeDictionaries();

        Assert.Equal("System", config.AppTheme);
        Assert.Equal(string.Empty, config.AppLanguage);
        Assert.Equal(string.Empty, config.BaselineDesktopKey);
        Assert.Equal(string.Empty, config.OriginalWallpaper);
        Assert.False(config.DesktopWallpapers.ContainsKey("bad"));
        Assert.False(config.DesktopWallpapers.ContainsKey("blank"));
        Assert.Equal("C:\\wall.jpg", config.DesktopWallpapers["ok"]);
        Assert.Empty(config.DesktopWeWallpapers);
        Assert.Empty(config.DesktopLivelyWallpapers);
        Assert.Empty(config.DesktopFrameRustWallpapers);
    }

    [Fact]
    public void ConfigService_LoadIoFailure_UsesDefaultsWithoutOverwritingExistingFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pdi-config-io-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var configPath = Path.Combine(dir, "config.json");
            const string original = "{\"EnableLog\":false,\"AppLanguage\":\"en-US\"}";
            File.WriteAllText(configPath, original);
            var service = new ConfigService(dir);

            using (File.Open(configPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                service.Load();
            }

            // 读取被长期占用时使用默认值，但 Save 不得把默认配置写回覆盖原文件
            Assert.True(service.Current.EnableLog);
            service.Save();
            Assert.Equal(original, File.ReadAllText(configPath));

            // 占用解除后重新加载应恢复正常并允许保存
            service.Load();
            Assert.False(service.Current.EnableLog);
            Assert.Equal("en-US", service.Current.AppLanguage);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task ConfigService_SerializeCurrent_RetriesWhileOtherThreadMutatesConfig()
    {
        var service = new ConfigService();
        service.Current.NormalizeDictionaries();
        using var cts = new CancellationTokenSource();
        var mutator = Task.Run(() =>
        {
            var i = 0;
            while (!cts.IsCancellationRequested)
            {
                service.Current.DesktopWallpapers["k" + (i % 40)] = "C://wall" + i + ".jpg";
                if (i % 3 == 0)
                {
                    service.Current.DesktopWallpapers.Remove("k" + ((i + 7) % 40));
                }
                service.Current.Hotkeys["h" + (i % 10)] = i;
                i++;
                Thread.Sleep(1);
            }
        });
        try
        {
            for (var n = 0; n < 30; n++)
            {
                var json = service.SerializeCurrent();
                Assert.Contains("DesktopWallpapers", json);
            }
        }
        finally
        {
            cts.Cancel();
            await mutator.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}

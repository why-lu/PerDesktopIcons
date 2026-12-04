using System.Collections.Generic;

namespace PerDesktopIcons.Models;

/// <summary>
/// 图标布局的纯计算逻辑（不依赖 WinUI/COM，可单元测试）。
/// 槽位到网格坐标的映射、位置合法性判断、图标库去重键。
/// </summary>
public static class IconLayoutMath
{
    public const int GridColumns = 8;
    public const int GridStepX = 96;
    public const int GridStepY = 112;
    public const int GridOriginX = 24;
    public const int GridOriginY = 24;

    /// <summary>槽位索引 → 网格左上角坐标（行列从 0 起，每行 8 个）。</summary>
    public static (int X, int Y) GridFor(int slot)
    {
        if (slot < 0)
        {
            slot = 0;
        }
        return (GridOriginX + (slot % GridColumns) * GridStepX,
                GridOriginY + (slot / GridColumns) * GridStepY);
    }

    /// <summary>
    /// 判断保存的坐标是否合理。Explorer 最小化窗口时可能给出 (-32000,-32000) 之类的哨兵值，
    /// 这类值必须退化成网格坐标，否则图标会跑到屏幕外。
    /// </summary>
    public static bool IsPositionValid(int x, int y) => x > -10000 && y > -10000;

    /// <summary>图标库去重键：来源(用户/公共) + 文件名，大小写不敏感由调用方 HashSet 保证。</summary>
    public static string DedupeKey(bool isPublic, string name) =>
        (isPublic ? "P|" : "U|") + name;

    /// <summary>虚拟项（回收站/此电脑等）在位置表中的 key 前缀。真实文件名不可能以此开头，避免冲突。</summary>
    public const string VirtualKeyPrefix = "\u0001V|";

    /// <summary>把虚拟项显示名转成位置表 key。</summary>
    public static string VirtualKey(string displayName) => VirtualKeyPrefix + displayName;

    /// <summary>判断是否虚拟项 key。</summary>
    public static bool IsVirtualKey(string key) =>
        key is not null && key.StartsWith(VirtualKeyPrefix, StringComparison.Ordinal);

    /// <summary>
    /// 判断 Shell SIGDN_DESKTOPABSOLUTEPARSING 解析名是否属于系统虚拟项（如 ::{645FF040-...} 回收站、
    /// ::{20D04FE0-...} 此电脑）。相比硬编码中文/英文显示名，CLSID 解析名不受系统语言与用户重命名影响。
    /// </summary>
    public static bool IsVirtualParsingName(string? parsingName) =>
        !string.IsNullOrWhiteSpace(parsingName) &&
        parsingName.StartsWith("::{", StringComparison.Ordinal);

    /// <summary>
    /// 生成显示器布局签名（如 "1920x1080@1" 或 "3840x1080@2"），用于按屏幕分辨率/显示器数量
    /// 分档保存和还原图标坐标，避免笔记本插拔外接显示器后图标坐标互相覆盖。
    /// </summary>
    public static string BuildDisplaySignature(int virtualWidth, int virtualHeight, int monitorCount)
    {
        var w = Math.Max(0, virtualWidth);
        var h = Math.Max(0, virtualHeight);
        var m = Math.Max(1, monitorCount);
        return w > 0 && h > 0 ? $"{w}x{h}@{m}" : "default";
    }

    /// <summary>
    /// 计算仍未到位的图标名：目标清单里的每一项，若在桌面视图中找不到（Explorer 异步加载迟到），
    /// 或观测坐标与目标不一致，都算未到位。
    /// 关键：不能只统计"视图里找得到且设置失败"的项——迟到的图标一旦被漏掉，
    /// 调用方会误判为"全部到位"而提前结束，随后 Explorer 把迟到图标塞进默认槽位，造成乱序。
    /// </summary>
    /// <param name="targets">目标位置：文件名 -> (X, Y)。</param>
    /// <param name="observed">本轮在桌面视图中实际观测到的位置：文件名 -> (X, Y)。</param>
    /// <returns>仍未到位的图标名（顺序与 targets 一致）。</returns>
    public static IReadOnlyList<string> FindUnpositioned(
        IReadOnlyDictionary<string, (int X, int Y)> targets,
        IReadOnlyDictionary<string, (int X, int Y)> observed)
    {
        var result = new List<string>();
        foreach (var (name, target) in targets)
        {
            if (!observed.TryGetValue(name, out var now) ||
                now.X != target.X || now.Y != target.Y)
            {
                result.Add(name);
            }
        }
        return result;
    }
}

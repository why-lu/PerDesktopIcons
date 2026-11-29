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
}

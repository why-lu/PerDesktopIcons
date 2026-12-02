namespace PerDesktopIcons.Models;

/// <summary>
/// 灵动岛推送内容的纯逻辑：把桌面序号与图标数格式化为卡片标题/正文。
/// 独立于网络与 UI，便于单元测试。
/// </summary>
public static class DynamicIslandMath
{
    /// <summary>卡片标题：如"桌面 2 · 12 个图标"。</summary>
    public static string BuildTitle(int desktopIndex, int iconCount)
    {
        var index = desktopIndex < 1 ? 1 : desktopIndex;
        var count = iconCount < 0 ? 0 : iconCount;
        return $"桌面 {index} · {count} 个图标";
    }

    /// <summary>
    /// 卡片稳定 ID：按本程序固定值，保证切桌面时更新同一张卡片而不是堆叠多张。
    /// </summary>
    public const string PushId = "perdesktopicons-desktop";

    /// <summary>上岛 API 地址（只监听本机回环）。</summary>
    public static string PushUrl(int port)
    {
        var p = port is >= 1 and <= 65535 ? port : 9840;
        return $"http://127.0.0.1:{p}/v1/island/push";
    }

    public static string HealthUrl(int port)
    {
        var p = port is >= 1 and <= 65535 ? port : 9840;
        return $"http://127.0.0.1:{p}/v1/health";
    }
}

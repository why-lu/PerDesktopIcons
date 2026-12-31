namespace PerDesktopIcons.Models;

/// <summary>
/// 退出同步到系统桌面的一条临时副本记录：记录副本所属的原桌面、来源、文件名
/// 以及复制时的文件指纹（长度 + 修改时间 ticks），供下次启动时安全回收并区分用户新文件。
/// </summary>
public sealed class ExitSyncEntry
{
    /// <summary>副本原本所属的虚拟桌面 key。</summary>
    public string DesktopKey { get; set; } = string.Empty;

    /// <summary>true 表示公共桌面，false 表示用户桌面。</summary>
    public bool IsPublic { get; set; }

    /// <summary>桌面图标文件名（不含路径）。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>复制时文件长度（字节）。</summary>
    public long Length { get; set; }

    /// <summary>复制时的最后修改时间（UTC ticks）。</summary>
    public long LastWriteUtcTicks { get; set; }
}

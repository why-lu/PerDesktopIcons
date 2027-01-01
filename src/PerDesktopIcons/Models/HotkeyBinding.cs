namespace PerDesktopIcons.Models;

/// <summary>
/// 一个全局快捷键绑定：Modifiers 为 RegisterHotKey 使用的 MOD_* 位掩码，VirtualKey 为虚拟键码。
/// </summary>
public sealed class HotkeyBinding
{
    public int Modifiers { get; set; }
    public int VirtualKey { get; set; }
}

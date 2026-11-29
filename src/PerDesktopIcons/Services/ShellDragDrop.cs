using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace PerDesktopIcons.Services;

/// <summary>
/// 用 Win32 原生 SHDoDragDrop 把文件路径以 CF_HDROP 格式拖到 Explorer 桌面。
/// WinUI 的 DataPackage.SetStorageItems 走 WinRT 数据模型，跨进程拖到 Explorer 不可靠；
/// CF_HDROP 是 Explorer 原生格式。这里用纯 COM 实现 IDataObject（不引入 WinForms，
/// 否则会和 WinUI 的 XAML 命名空间冲突），参考 .NET 官方 FileDrop 实现。
/// </summary>
public static class ShellDragDrop
{
    private const uint DROPEFFECT_COPY = 1;
    private const int DRAGDROP_S_DROP = 0x00040100;

    private const int CF_HDROP = 15;
    private const int DVASPECT_CONTENT = 1;
    private const int TYMED_HGLOBAL = 1;
    private const int S_OK = 0;
    private const int E_FAIL = unchecked((int)0x80004005);
    private const int E_INVALIDARG = unchecked((int)0x80070057);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHDoDragDrop(
        IntPtr hwnd, IntPtr pdata, IntPtr pdropsource, uint dwEffect, out uint pdwEffect);

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(IntPtr reserved);

    [DllImport("ole32.dll")]
    private static extern int RegisterClipboardFormatW(string format);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr handle);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr handle);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int DragQueryFileW(IntPtr hDrop, uint index, System.Text.StringBuilder? lpszFile, uint cch);

    /// <summary>
    /// 在窗口 hwnd 上开始原生拖放，把 files 拖出去。必须在 UI 线程、鼠标按下时调用；
    /// 调用会阻塞到用户放开鼠标。返回是否成功放到目标。
    /// </summary>
    public static bool DragFiles(IntPtr hwnd, IEnumerable<string> files)
    {
        var list = files.Where(f => !string.IsNullOrWhiteSpace(f) && File.Exists(f)).ToList();
        if (list.Count == 0)
        {
            return false;
        }

        try
        {
            OleInitialize(IntPtr.Zero);
            IDataObject dataObject = new FileDropDataObject(list);
            var pData = Marshal.GetComInterfaceForObject(dataObject, typeof(IDataObject));
            try
            {
                var hr = SHDoDragDrop(hwnd, pData, IntPtr.Zero, DROPEFFECT_COPY, out _);
                return hr == DRAGDROP_S_DROP;
            }
            finally
            {
                Marshal.Release(pData);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"原生拖放失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>最小 IDataObject 实现：只提供 CF_HDROP（DROPFILES + 双 NUL 结尾的路径列表）。</summary>
    private sealed class FileDropDataObject : IDataObject
    {
        private readonly List<string> _files;

        public FileDropDataObject(List<string> files) => _files = files;

        public void SetData(ref FORMATETC formatIn, ref STGMEDIUM medium, bool release)
        {
            throw new NotImplementedException();
        }

        public void GetData(ref FORMATETC format, out STGMEDIUM medium)
        {
            medium = default;
            if (format.cfFormat != CF_HDROP ||
                (format.dwAspect & (DVASPECT)DVASPECT_CONTENT) == 0 ||
                (format.tymed & (TYMED)TYMED_HGLOBAL) == 0)
            {
                Marshal.ThrowExceptionForHR(E_FAIL);
            }

            // DROPFILES 结构：pFiles(4) + pt(8) + fNC(4) + fWide(4) = 20 字节
            const int headerSize = 20;
            var paths = string.Join("\0", _files) + "\0\0";
            var bytes = System.Text.Encoding.Unicode.GetBytes(paths);
            var total = headerSize + bytes.Length;
            var hGlobal = GlobalAlloc(0, new UIntPtr((uint)total));
            if (hGlobal == IntPtr.Zero)
            {
                Marshal.ThrowExceptionForHR(E_FAIL);
            }
            var ptr = GlobalLock(hGlobal);
            try
            {
                // pFiles = 相对结构起始处的偏移（宽字符路径数据处）
                Marshal.WriteInt32(ptr, 0, headerSize);
                Marshal.WriteInt32(ptr, 4, 0); // pt.x
                Marshal.WriteInt32(ptr, 8, 0); // pt.y
                Marshal.WriteInt32(ptr, 12, 0); // fNC
                Marshal.WriteInt32(ptr, 16, 1); // fWide = TRUE
                Marshal.Copy(bytes, 0, IntPtr.Add(ptr, headerSize), bytes.Length);
            }
            finally
            {
                GlobalUnlock(hGlobal);
            }

            medium.tymed = (TYMED)TYMED_HGLOBAL;
            medium.unionmember = hGlobal;
            medium.pUnkForRelease = null;
        }

        public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium)
        {
            throw new NotImplementedException();
        }

        public int QueryGetData(ref FORMATETC format)
        {
            if (format.cfFormat == CF_HDROP &&
                (format.dwAspect & (DVASPECT)DVASPECT_CONTENT) != 0 &&
                (format.tymed & (TYMED)TYMED_HGLOBAL) != 0)
            {
                return S_OK;
            }
            return E_FAIL;
        }

        public int GetCanonicalFormatEtc(ref FORMATETC formatIn, out FORMATETC formatOut)
        {
            formatOut = formatIn;
            formatOut.ptd = IntPtr.Zero;
            return E_FAIL;
        }

        public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
        {
            if (direction == DATADIR.DATADIR_GET)
            {
                var fmt = new FORMATETC
                {
                    cfFormat = (short)CF_HDROP,
                    dwAspect = (DVASPECT)DVASPECT_CONTENT,
                    lindex = -1,
                    tymed = (TYMED)TYMED_HGLOBAL,
                    ptd = IntPtr.Zero,
                };
                return new FormatEtcEnumerator(new[] { fmt });
            }
            return new FormatEtcEnumerator(Array.Empty<FORMATETC>());
        }

        public int DAdvise(ref FORMATETC format, ADVF advf, IAdviseSink adviseSink, out int connection)
        {
            connection = 0;
            return E_FAIL;
        }

        public void DUnadvise(int connection) { }

        public int EnumDAdvise(out IEnumSTATDATA? enumAdvise)
        {
            enumAdvise = null;
            return E_FAIL;
        }

        private sealed class FormatEtcEnumerator : IEnumFORMATETC
        {
            private readonly FORMATETC[] _items;
            private int _index;

            public FormatEtcEnumerator(FORMATETC[] items) => _items = items;

            public int Skip(int celt)
            {
                _index += celt;
                return _index <= _items.Length ? S_OK : 1;
            }

            public int Reset()
            {
                _index = 0;
                return S_OK;
            }

            public void Clone(out IEnumFORMATETC clone) =>
                clone = new FormatEtcEnumerator(_items) { _index = _index };

            public int Next(int celt, FORMATETC[] rgelt, int[]? pceltFetched)
            {
                var fetched = 0;
                while (fetched < celt && _index < _items.Length)
                {
                    rgelt[fetched] = _items[_index++];
                    fetched++;
                }
                pceltFetched?[0] = fetched;
                return fetched == celt ? S_OK : 1; // S_FALSE
            }
        }
    }
}

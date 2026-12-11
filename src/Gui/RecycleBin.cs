using System.Runtime.InteropServices;

namespace TuneShelf.Gui;

/// <summary>ファイルをごみ箱へ移す (Windows のシェル。完全には削除しない)。</summary>
internal static class RecycleBin
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

    /// <summary>1 ファイルをごみ箱へ。ごみ箱が使えない (ネットワークドライブなど) ときは削除せずに false を返す。</summary>
    public static bool Send(string path, out string? error)
    {
        error = null;
        // ごみ箱に入らないドライブでは完全に削除されてしまうので、ネットワークドライブ・UNC パスは扱わない
        try
        {
            var root = System.IO.Path.GetPathRoot(path) ?? "";
            if (root.StartsWith(@"\\") || new System.IO.DriveInfo(root).DriveType is System.IO.DriveType.Network or System.IO.DriveType.Unknown)
            { error = "ネットワーク上のファイルはごみ箱に入らないため、移しませんでした"; return false; }
        }
        catch { }
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE, pFrom = path + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING,
        };
        var r = SHFileOperation(ref op);
        if (r != 0 || op.fAnyOperationsAborted != 0) { error = $"ごみ箱へ移せませんでした (コード {r})"; return false; }
        return !System.IO.File.Exists(path);
    }
}

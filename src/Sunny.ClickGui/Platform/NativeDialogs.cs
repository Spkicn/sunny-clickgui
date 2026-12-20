using System.Runtime.InteropServices;

namespace Sunny.ClickGui.Platform;

internal static class NativeDialogs
{
    public static string? BrowseFile(IntPtr ownerHwnd, string? initialPath = null, string? title = null, string? filter = null)
    {
        try
        {
            var ofn = new OPENFILENAMEW();
            ofn.lStructSize = Marshal.SizeOf<OPENFILENAMEW>();
            ofn.hwndOwner = ownerHwnd;
            ofn.lpstrFilter = filter ?? "All Files\0*.*\0Fonts (*.ttf;*.otf)\0*.ttf;*.otf\0Config (*.json)\0*.json\0\0";
            ofn.lpstrFile = new string('\0', 1024);
            ofn.nMaxFile = 1024;
            if (!string.IsNullOrWhiteSpace(initialPath))
            {
                string? dir = Path.GetDirectoryName(initialPath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    ofn.lpstrInitialDir = dir;
                }
            }
            ofn.lpstrTitle = title ?? "Select File";
            ofn.Flags = 0x00080000 | 0x00001000 | 0x00000008; // OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_NOCHANGEDIR

            if (GetOpenFileNameW(ref ofn))
            {
                int nullIdx = ofn.lpstrFile.IndexOf('\0');
                return nullIdx >= 0 ? ofn.lpstrFile[..nullIdx] : ofn.lpstrFile;
            }
        }
        catch
        {
            // Ignore dialog errors
        }
        return null;
    }

    public static string? BrowseFolder(IntPtr ownerHwnd)
    {
        try
        {
            var bi = new BROWSEINFOW
            {
                hwndOwner = ownerHwnd,
                lpszTitle = "Select Folder",
                ulFlags = 0x00000040 | 0x00000001 // BIF_NEWDIALOGSTYLE | BIF_RETURNONLYFSDIRS
            };
            IntPtr pidl = SHBrowseForFolderW(ref bi);
            if (pidl != IntPtr.Zero)
            {
                try
                {
                    IntPtr buf = Marshal.AllocHGlobal(1024 * 2);
                    try
                    {
                        if (SHGetPathFromIDListW(pidl, buf))
                        {
                            return Marshal.PtrToStringUni(buf);
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
                finally { CoTaskMemFree(pidl); }
            }
        }
        catch
        {
            // Ignore dialog errors
        }
        return null;
    }

    public static string ReadClipboardText()
    {
        try
        {
            if (!OpenClipboard(IntPtr.Zero)) return string.Empty;
            try
            {
                IntPtr hData = GetClipboardData(13); // CF_UNICODETEXT
                if (hData == IntPtr.Zero) return string.Empty;
                IntPtr ptr = GlobalLock(hData);
                if (ptr == IntPtr.Zero) return string.Empty;
                try { return Marshal.PtrToStringUni(ptr) ?? string.Empty; }
                finally { GlobalUnlock(hData); }
            }
            finally { CloseClipboard(); }
        }
        catch { return string.Empty; }
    }

    public static void WriteClipboardText(string text)
    {
        try
        {
            if (!OpenClipboard(IntPtr.Zero)) return;
            try
            {
                EmptyClipboard();
                IntPtr hGlobal = Marshal.StringToHGlobalUni(text ?? string.Empty);
                if (SetClipboardData(13, hGlobal) == IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(hGlobal);
                }
            }
            finally { CloseClipboard(); }
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENFILENAMEW
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public string lpstrFilter;
        public string? lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public string lpstrFile;
        public int nMaxFile;
        public string? lpstrFileTitle;
        public int nMaxFileTitle;
        public string? lpstrInitialDir;
        public string? lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public string? lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public string? lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BROWSEINFOW
    {
        public IntPtr hwndOwner;
        public IntPtr pidlRoot;
        public IntPtr pszDisplayName;
        public string lpszTitle;
        public uint ulFlags;
        public IntPtr lpfn;
        public IntPtr lParam;
        public int iImage;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetOpenFileNameW(ref OPENFILENAMEW lpofn);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHBrowseForFolderW(ref BROWSEINFOW lpbi);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SHGetPathFromIDListW(IntPtr pidl, IntPtr pszPath);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr hWndNewOwner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint uFormat);
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr hMem);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr hMem);
}

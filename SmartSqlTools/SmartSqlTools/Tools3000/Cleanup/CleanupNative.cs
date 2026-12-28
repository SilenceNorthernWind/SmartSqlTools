using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SmartSqlTools.Tools3000.Cleanup
{
    /// <summary>
    /// Shell 回收站与 SHFileOperation 封装（参考 BitBroom SafeDeleter）。
    /// 删除优先走回收站； SHFileOperation 批量提交，失败再按文件存在性复核。
    /// </summary>
    public static class CleanupNative
    {
        private const uint FO_DELETE = 3;
        private const ushort FOF_SILENT = 0x0004;
        private const ushort FOF_NOCONFIRMATION = 0x0010;
        private const ushort FOF_ALLOWUNDO = 0x0040;
        private const ushort FOF_NOCONFIRMMKDIR = 0x0200;
        private const ushort FOF_NOERRORUI = 0x0400;

        private const uint SHERB_NOCONFIRMATION = 0x00000001;
        private const uint SHERB_NOPROGRESSUI = 0x00000002;
        private const uint SHERB_NOSOUND = 0x00000004;

        [StructLayout(LayoutKind.Sequential)]
        private struct SHQUERYRBINFO
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        public static bool TryGetRecycleBinSize(out long bytes, out int items)
        {
            bytes = 0;
            items = 0;
            try
            {
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO)) };
                var hr = SHQueryRecycleBin(null, ref info);
                if (hr != 0)
                {
                    return false;
                }
                bytes = info.i64Size;
                items = info.i64NumItems > int.MaxValue ? int.MaxValue : (int)info.i64NumItems;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool EmptyRecycleBin(out string error)
        {
            error = string.Empty;
            try
            {
                var hr = SHEmptyRecycleBin(IntPtr.Zero, null,
                    SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                if (hr != 0)
                {
                    error = "清空回收站失败，HRESULT=0x" + hr.ToString("X8");
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 回收站批量删除。返回 true 表示 Shell 报告成功；调用方仍需校验文件是否存在。
        /// </summary>
        public static bool MoveToRecycleBin(IList<string> paths, out string error)
        {
            error = string.Empty;
            if (paths == null || paths.Count == 0)
            {
                return true;
            }
            try
            {
                var builder = new StringBuilder();
                foreach (var path in paths)
                {
                    builder.Append(path);
                    builder.Append('\0');
                }
                builder.Append('\0');
                var op = new SHFILEOPSTRUCT
                {
                    wFunc = FO_DELETE,
                    pFrom = builder.ToString(),
                    fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_NOCONFIRMMKDIR)
                };
                var code = SHFileOperation(ref op);
                if (code != 0)
                {
                    error = "SHFileOperation 返回 " + code;
                    return false;
                }
                if (op.fAnyOperationsAborted)
                {
                    error = "操作被中止（部分文件被占用）";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 永久删除单个文件：清除只读后重试一次；共享冲突直接放弃，不反复重试。
        /// </summary>
        public static bool DeletePermanent(string path, out string error)
        {
            error = string.Empty;
            var extended = CleanupPathGuard.ToExtendedPath(path);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if ((File.GetAttributes(extended) & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(extended, File.GetAttributes(extended) & ~FileAttributes.ReadOnly);
                    }
                    File.Delete(extended);
                    return true;
                }
                catch (FileNotFoundException)
                {
                    return true;
                }
                catch (DirectoryNotFoundException)
                {
                    return true;
                }
                catch (UnauthorizedAccessException ex)
                {
                    error = ex.Message;
                    return false;
                }
                catch (IOException ex)
                {
                    error = ex.Message;
                    if (attempt == 0)
                    {
                        System.Threading.Thread.Sleep(40);
                        continue;
                    }
                    return false;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return false;
                }
            }
            return false;
        }
    }
}

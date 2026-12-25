using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace SmartSqlTools.Tools3000
{
    public sealed class MftEntry
    {
        public string FullPath { get; set; }
        public DateTime ModifiedTime { get; set; }
        public bool IsDirectory { get; set; }
    }

    /// <summary>
    /// 通过 USN / MFT（FSCTL_ENUM_USN_DATA）快速枚举整卷文件。
    /// 需要管理员权限，且只支持盘符根目录；失败时由调用方回落到目录扫描。
    /// </summary>
    internal static class MftEnumerator
    {
        private const int BufferSize = 1024 * 1024;
        private const int MaxRecords = 400000;
        private const uint FileAttributeDirectory = 0x10;
        private const uint FileAttributeHidden = 0x2;
        private const uint FileAttributeSystem = 0x4;
        private const uint FileAttributeReparsePoint = 0x400;
        private const int ErrorHandleEof = 38;

        [StructLayout(LayoutKind.Sequential)]
        private struct MftEnumData
        {
            public ulong StartFileReferenceNumber;
            public long LowUsn;
            public long HighUsn;
        }

        private sealed class Node
        {
            public ulong Parent;
            public string Name;
            public bool IsDirectory;
            public bool IsHiddenOrSystem;
            public bool IsReparsePoint;
            public DateTime ModifiedTime;
        }

        public static bool TryEnumerate(string driveRoot, out List<MftEntry> entries, out string error)
        {
            entries = new List<MftEntry>();
            error = string.Empty;

            string rootPath;
            try
            {
                rootPath = Path.GetPathRoot(Path.GetFullPath(driveRoot));
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }

            if (string.IsNullOrEmpty(rootPath) ||
                !string.Equals(rootPath.TrimEnd('\\'), driveRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                error = "MFT 仅支持盘符根目录，子目录自动使用目录扫描";
                return false;
            }

            var volume = @"\\.\" + rootPath.TrimEnd('\\');
            var handle = NativeMethods.CreateFile(
                volume,
                NativeMethods.GENERIC_READ,
                NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE | NativeMethods.FILE_SHARE_DELETE,
                IntPtr.Zero,
                NativeMethods.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            {
                var code = Marshal.GetLastWin32Error();
                error = code == 5 ? "读取 MFT 需要以管理员身份运行" : $"打开卷失败，错误码 {code}";
                return false;
            }

            var nodes = new Dictionary<ulong, Node>();
            nodes[5] = new Node { Parent = 5, Name = string.Empty, IsDirectory = true, ModifiedTime = DateTime.MinValue };

            var input = new MftEnumData
            {
                StartFileReferenceNumber = 0,
                LowUsn = 0,
                HighUsn = long.MaxValue
            };

            var inputSize = Marshal.SizeOf<MftEnumData>();
            var inPtr = Marshal.AllocHGlobal(inputSize);
            var outPtr = Marshal.AllocHGlobal(BufferSize);

            try
            {
                while (nodes.Count < MaxRecords)
                {
                    Marshal.StructureToPtr(input, inPtr, false);
                    if (!NativeMethods.DeviceIoControl(
                        handle,
                        NativeMethods.FSCTL_ENUM_USN_DATA,
                        inPtr,
                        inputSize,
                        outPtr,
                        BufferSize,
                        out var bytesReturned,
                        IntPtr.Zero))
                    {
                        var code = Marshal.GetLastWin32Error();
                        if (code == ErrorHandleEof)
                        {
                            break;
                        }
                        error = code == 5 ? "读取 MFT 需要以管理员身份运行" : $"枚举 MFT 失败，错误码 {code}";
                        return false;
                    }

                    if (bytesReturned <= 8)
                    {
                        break;
                    }

                    var nextStart = Marshal.ReadInt64(outPtr, 0);
                    var offset = 8;
                    while (offset + 60 <= bytesReturned)
                    {
                        var recordLength = Marshal.ReadInt32(outPtr, offset);
                        if (recordLength <= 0 || offset + recordLength > bytesReturned)
                        {
                            break;
                        }

                        var majorVersion = (ushort)Marshal.ReadInt16(outPtr, offset + 4);
                        if (majorVersion == 2)
                        {
                            var frn = (ulong)Marshal.ReadInt64(outPtr, offset + 8);
                            var parent = (ulong)Marshal.ReadInt64(outPtr, offset + 16);
                            var timestamp = Marshal.ReadInt64(outPtr, offset + 32);
                            var attributes = (uint)Marshal.ReadInt32(outPtr, offset + 52);
                            var nameLength = (ushort)Marshal.ReadInt16(outPtr, offset + 56);
                            var nameOffset = (ushort)Marshal.ReadInt16(outPtr, offset + 58);

                            if (nameLength > 0 && offset + nameOffset + nameLength <= bytesReturned)
                            {
                                var name = Marshal.PtrToStringUni(
                                    IntPtr.Add(outPtr, offset + nameOffset),
                                    nameLength / 2);
                                if (!string.IsNullOrEmpty(name) && !nodes.ContainsKey(frn))
                                {
                                    DateTime modified;
                                    try
                                    {
                                        modified = timestamp > 0
                                            ? DateTime.FromFileTimeUtc(timestamp).ToLocalTime()
                                            : DateTime.MinValue;
                                    }
                                    catch
                                    {
                                        modified = DateTime.MinValue;
                                    }
                                    nodes[frn] = new Node
                                    {
                                        Parent = parent,
                                        Name = name,
                                        IsDirectory = (attributes & FileAttributeDirectory) != 0,
                                        IsHiddenOrSystem = (attributes & (FileAttributeHidden | FileAttributeSystem)) != 0,
                                        IsReparsePoint = (attributes & FileAttributeReparsePoint) != 0,
                                        ModifiedTime = modified
                                    };
                                }
                            }
                        }

                        offset += recordLength;
                        if (nodes.Count >= MaxRecords)
                        {
                            break;
                        }
                    }

                    input.StartFileReferenceNumber = (ulong)nextStart;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(inPtr);
                Marshal.FreeHGlobal(outPtr);
                NativeMethods.CloseHandle(handle);
            }

            // 根据父节点引用号重建完整路径
            var cache = new Dictionary<ulong, string>();
            var visited = new HashSet<ulong>();
            string Resolve(ulong frn, int depth)
            {
                if (cache.TryGetValue(frn, out var cached))
                {
                    return cached;
                }
                if (depth > 128 || !nodes.TryGetValue(frn, out var node))
                {
                    return null;
                }
                if (frn == 5)
                {
                    // Path.GetPathRoot 对盘符根目录返回 "C:\"，保留尾部斜杠供 Path.Combine 使用
                    return rootPath;
                }
                if (!visited.Add(frn))
                {
                    return null;
                }
                string parentPath;
                try
                {
                    parentPath = Resolve(node.Parent, depth + 1);
                }
                finally
                {
                    visited.Remove(frn);
                }
                if (parentPath == null)
                {
                    return null;
                }
                var full = Path.Combine(parentPath, node.Name);
                cache[frn] = full;
                return full;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in nodes)
            {
                // 根节点本身不进入索引；隐藏/系统项和重解析点（junction）跳过，
                // 否则全盘索引会收集大量系统文件并产生循环路径。
                if (pair.Key == 5 || pair.Value.IsHiddenOrSystem || pair.Value.IsReparsePoint)
                {
                    continue;
                }
                var path = Resolve(pair.Key, 0);
                if (!string.IsNullOrEmpty(path) && seen.Add(path))
                {
                    entries.Add(new MftEntry
                    {
                        FullPath = path,
                        ModifiedTime = pair.Value.ModifiedTime,
                        IsDirectory = pair.Value.IsDirectory
                    });
                }
            }
            return true;
        }
    }
}

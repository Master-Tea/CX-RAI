using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using CXRemote;

namespace CXRAIHelper
{
    // Read-only UWP command bridge operation. The heartbeat agent never calls this or claims a task.
    internal static class RemoteDirectoryInspector
    {
        [StructLayout(LayoutKind.Sequential)] private struct FileIdInfo { public ulong Volume, Low, High; }
        [StructLayout(LayoutKind.Sequential)] private struct ByHandleInfo
        {
            public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out FileIdInfo value, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleInfo value);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint length, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetVolumeInformationByHandleW(SafeFileHandle handle, StringBuilder volume, uint volumeSize,
            out uint serial, out uint component, out uint flags, StringBuilder filesystem, uint filesystemSize);

        public static RemoteDirectoryIdentity Read(string localPath)
        {
            if (string.IsNullOrWhiteSpace(localPath) || !Path.IsPathRooted(localPath)) throw new IOException("Local directory required");
            // Follow junctions, then identify the target. No sharing DELETE while the query is in progress.
            using (var handle = CreateFile(localPath, 0, 3, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
            {
                if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                FileIdInfo id; ByHandleInfo info;
                if (!GetFileInformationByHandleEx(handle, 18, out id, (uint)Marshal.SizeOf(typeof(FileIdInfo))) ||
                    !GetFileInformationByHandle(handle, out info)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if ((info.Attributes & 0x10) == 0) throw new IOException("Not a directory");
                uint serial, component, flags;
                var filesystem = new StringBuilder(64);
                if (!GetVolumeInformationByHandleW(handle, null, 0, out serial, out component, out flags, filesystem, 64) ||
                    (filesystem.ToString() != "NTFS" && filesystem.ToString() != "ReFS"))
                    throw new IOException("Stable local NTFS/ReFS directory identity required");
                var path = new StringBuilder(32768);
                // Volume GUID, not a mutable drive-letter mapping. Unsupported/network targets fail closed.
                uint length = GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, 1);
                if (length == 0 || length >= path.Capacity) throw new Win32Exception(Marshal.GetLastWin32Error());
                var display = new StringBuilder(32768);
                uint displayLength = GetFinalPathNameByHandle(handle, display, (uint)display.Capacity, 0);
                if (displayLength == 0 || displayLength >= display.Capacity) throw new Win32Exception(Marshal.GetLastWin32Error());
                string displayPath = display.ToString();
                if (displayPath.StartsWith(@"\\?\")) displayPath = displayPath.Substring(4);
                var result = new RemoteDirectoryIdentity {
                    FinalPath = path.ToString(), DisplayPath = displayPath, VolumeId = id.Volume.ToString("x16"),
                    FileId = id.High.ToString("x16") + id.Low.ToString("x16"),
                    Created = (((ulong)info.CreationHigh << 32) | info.CreationLow).ToString("x16")
                };
                if (!result.IsValid()) throw new IOException("Stable directory identity unavailable");
                return result;
            }
        }
    }
}

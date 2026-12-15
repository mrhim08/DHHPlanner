using System;
using System.IO;
using System.Runtime.InteropServices;

namespace MissionPlanner.Utilities
{
    /// <summary>
    /// Whether a folder is a junction or a symbolic link, which can lead out of the install folder, rather than one
    /// that only has the reparse point attribute: OneDrive and other cloud folders have it too, and are ordinary.
    /// </summary>
    internal static class FolderLinks
    {
        private const uint MountPoint = 0xA0000003;
        private const uint Symlink = 0xA000000C;

        public static bool IsLinkTag(uint tag)
        {
            return tag == MountPoint || tag == Symlink;
        }

        public static bool IsLink(string directory)
        {
            try
            {
                var trimmed = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (trimmed.Length == 0)
                    trimmed = directory;

                var info = new DirectoryInfo(trimmed);
                if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) == 0)
                    return false;

                // no P/Invoke here: a reparse point is a symbolic link
                if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                    return true;

                WIN32_FIND_DATA data;
                var handle = FindFirstFileW(trimmed, out data);
                if (handle == new IntPtr(-1))
                    return true;

                FindClose(handle);
                return IsLinkTag(data.dwReserved0);
            }
            catch
            {
                // the tag can't be read: taken as a link, as leaving a file of the update alone is safer than
                // following a link out of the install folder
                return true;
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WIN32_FIND_DATA
        {
            public uint dwFileAttributes;
            // three FILETIMEs, as pairs of uint so they align as they do natively
            public uint ftCreationTimeLow, ftCreationTimeHigh;
            public uint ftLastAccessTimeLow, ftLastAccessTimeHigh;
            public uint ftLastWriteTimeLow, ftLastWriteTimeHigh;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string cAlternateFileName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstFileW(string fileName, out WIN32_FIND_DATA data);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FindClose(IntPtr handle);
    }
}

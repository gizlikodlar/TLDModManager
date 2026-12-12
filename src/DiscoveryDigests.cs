using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        // This cache is for listing updates. Transaction and manual trust paths use Digest.
        private static readonly object DiscoveryDigestLock = new();
        private static readonly Dictionary<string, (FileStamp Stamp, string Digest)> DiscoveryDigests =
            new(StringComparer.OrdinalIgnoreCase);

        internal static string DiscoveryDigest(string path)
        {
            if (!OperatingSystem.IsWindows()) return Digest(path);
            using var stream = File.OpenRead(path);
            if (!TryFileStamp(stream, out var stamp)) return HashDiscoveryFile(stream);
            lock (DiscoveryDigestLock)
                if (DiscoveryDigests.TryGetValue(path, out var cached) && cached.Stamp == stamp)
                    return cached.Digest;

            string digest = HashDiscoveryFile(stream);
            if (TryFileStamp(stream, out var after) && after == stamp)
            {
                lock (DiscoveryDigestLock)
                {
                    if (DiscoveryDigests.Count >= 2048 && !DiscoveryDigests.ContainsKey(path))
                        DiscoveryDigests.Clear();
                    DiscoveryDigests[path] = (stamp, digest);
                }
            }
            return digest;
        }

        private static string HashDiscoveryFile(Stream stream)
        {
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream));
        }

        internal readonly record struct FileStamp(ulong Volume, ulong IdLow, ulong IdHigh,
            long Created, long Changed, long Written, long Length);

        internal static FileStamp? ReadFileStamp(string path)
        {
            using var stream = File.OpenRead(path);
            return OperatingSystem.IsWindows() && TryFileStamp(stream, out var stamp) ? stamp : null;
        }

        private static bool TryFileStamp(FileStream stream, out FileStamp stamp)
        {
            var handle = stream.SafeFileHandle;
            if (GetFileInformationByHandleEx(handle, 0, out FileBasicInformation info, 40) &&
                info.Changed > 0 &&
                GetFileInformationByHandleEx(handle, 18, out FileIdInformation id, 24) &&
                (id.Low != 0 || id.High != 0))
            {
                stamp = new FileStamp(id.Volume, id.Low, id.High, info.Created, info.Changed, info.Written, stream.Length);
                return true;
            }
            stamp = default;
            return false;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileBasicInformation
        {
            public long Created, Accessed, Written, Changed;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileIdInformation
        {
            public ulong Volume, Low, High;
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind,
            out FileBasicInformation information, uint size);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind,
            out FileIdInformation information, uint size);
    }
}

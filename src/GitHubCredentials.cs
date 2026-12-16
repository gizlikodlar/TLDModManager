using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace TldModManager
{
    internal static class GitHubCredentials
    {
        private const string Target = "TLD Mod Manager/GitHub/" + GitHubSession.ClientId;
        private const uint Generic = 1;
        private const int NotFound = 1168;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Credential
        {
            internal uint Flags, Type;
            internal string TargetName, Comment;
            internal long LastWritten;
            internal uint Size;
            internal IntPtr Blob;
            internal uint Persist, AttributeCount;
            internal IntPtr Attributes;
            internal string TargetAlias, UserName;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredWrite(ref Credential credential, uint flags);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredDelete(string target, uint type, uint flags);
        [DllImport("advapi32.dll")]
        private static extern void CredFree(IntPtr credential);

        internal static GitHubSession.Credentials Read()
        {
            if (!OperatingSystem.IsWindows()) return null;
            if (!CredRead(Target, Generic, 0, out var pointer))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == NotFound) return null;
                throw new Win32Exception(error);
            }
            try
            {
                var value = Marshal.PtrToStructure<Credential>(pointer);
                if (value.Size == 0 || value.Size > 2560) return null;
                var bytes = new byte[value.Size];
                try
                {
                    Marshal.Copy(value.Blob, bytes, 0, bytes.Length);
                    return JsonSerializer.Deserialize<GitHubSession.Credentials>(bytes);
                }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
            finally { CredFree(pointer); }
        }

        internal static void Write(GitHubSession.Credentials value)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var credential = new Credential { Type = Generic, TargetName = Target, UserName = value.Login,
                    Persist = 2, Size = (uint)bytes.Length, Blob = handle.AddrOfPinnedObject() };
                if (!CredWrite(ref credential, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
                handle.Free();
            }
        }

        internal static void Delete()
        {
            if (!OperatingSystem.IsWindows() || CredDelete(Target, Generic, 0)) return;
            int error = Marshal.GetLastWin32Error();
            if (error != NotFound) throw new Win32Exception(error);
        }
    }
}

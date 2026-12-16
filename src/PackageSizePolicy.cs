using System;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Mono.Cecil;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        private static readonly PackageSizeLimits SizeLimits = ReadPackageSizeLimits();
        internal static long MaxDllBytes => SizeLimits.DllBytes;
        internal static long MaxArchiveBytes => SizeLimits.ArchiveBytes;
        internal static long MaxExpandedBytes => SizeLimits.ExpandedBytes;
        private static long MaxMetadataBytes => SizeLimits.MetadataBytes;

        private static PackageSizeLimits ReadPackageSizeLimits()
        {
            using var resource = typeof(DllPackage).Assembly.GetManifestResourceStream("PackageSizePolicy.json")
                ?? throw new IOException("The package size policy resource is missing.");
            using var json = JsonDocument.Parse(resource);
            var policy = json.RootElement;
            var limits = new PackageSizeLimits(policy.GetProperty("dllBytes").GetInt64(),
                policy.GetProperty("archiveBytes").GetInt64(), policy.GetProperty("expandedBytes").GetInt64(),
                policy.GetProperty("metadataBytes").GetInt64());
            if (limits.MetadataBytes <= 0 || limits.MetadataBytes > limits.DllBytes ||
                limits.DllBytes > limits.ArchiveBytes || limits.ArchiveBytes > limits.ExpandedBytes)
                throw new IOException("Invalid package size policy.");
            return limits;
        }

        internal static long MaxAssetBytes(string originalName)
        {
            string extension = Path.GetExtension(originalName);
            if (string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase)) return MaxDllBytes;
            return MaxArchiveBytes;
        }

        internal static long MaxInstalledMemberBytes(string originalName) =>
            originalName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || IsComponentPath(originalName)
                ? MaxAssetBytes(originalName) : MaxExpandedBytes;

        internal static bool IsSupportedAssetSize(string originalName, long bytes) =>
            bytes > 0 && bytes <= MaxAssetBytes(originalName);

        internal static AssemblyDefinition ReadPackageAssembly(string path)
        {
            // Inspect the CLI headers without loading resource sections or executing the assembly.
            using var file = File.OpenRead(path);
            using var pe = new PEReader(file);
            int metadataBytes = pe.PEHeaders.MetadataSize;
            if (!pe.HasMetadata) throw new BadImageFormatException("The file has no managed assembly metadata.");
            if (metadataBytes > MaxMetadataBytes)
                throw new IOException($"DLL metadata exceeds the supported size limit ({MaxMetadataBytes:N0} bytes).");
            return AssemblyDefinition.ReadAssembly(path, new ReaderParameters(ReadingMode.Deferred) { InMemory = false });
        }

        private readonly record struct PackageSizeLimits(long DllBytes, long ArchiveBytes, long ExpandedBytes, long MetadataBytes);
    }
}

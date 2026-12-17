using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        // An on-demand proof reads only a small alternate executable. The install limits are independent.
        private const long AlternativeInspectionBytes = 16 * 1024 * 1024;

        internal static bool CanInspectReleaseAlternative(long primary, long alternate) =>
            primary is > 0 and <= AlternativeInspectionBytes && alternate is > 0 and <= AlternativeInspectionBytes;

        internal static async Task VerifyReleaseAlternative(Asset alternative, string file, string primaryPath,
            PackageIdentity identity, CancellationToken token)
        {
            string archive = await Stage(null, alternative, (_, _) => { }, () => { }, token).ConfigureAwait(false);
            string staged = archive + ".alternative.stage";
            try
            {
                string name = Uri.UnescapeDataString(alternative.Url.Segments[^1]);
                if (Path.GetExtension(name).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    using var zip = OpenVerifiedZip(archive);
                    var member = OnlyAlternativeDll(zip.Entries, entry =>
                        {
                            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 ||
                                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                                throw UnsupportedPackage("The alternative archive contains a linked member.");
                            return entry.FullName;
                        }, entry => entry.Length,
                        entry => entry.FullName.EndsWith("/", StringComparison.Ordinal), file);
                    await StageArchiveEntry(member, staged, new byte[64 * 1024], token).ConfigureAwait(false);
                }
                else
                {
                    _ = EmbeddedDependencies.Load("SharpCompress");
                    ReadCompressedAlternative(archive, name, file, staged, token);
                }

                token.ThrowIfCancellationRequested();
                var alternate = InspectInstallForReview(staged, identity.Version, new(), true);
                using var primary = ReadPackageAssembly(primaryPath);
                using var secondary = ReadPackageAssembly(staged);
                if (identity.Plugin || alternate.Plugin || identity.Name != alternate.Name || identity.Author != alternate.Author ||
                    identity.Assembly != alternate.Assembly || identity.TargetGame != alternate.TargetGame ||
                    identity.Assembly + ".dll" != file || primary.Name.FullName != secondary.Name.FullName ||
                    !new HashSet<string>(primary.MainModule.AssemblyReferences.Select(reference => reference.FullName), StringComparer.Ordinal)
                        .SetEquals(secondary.MainModule.AssemblyReferences.Select(reference => reference.FullName)) ||
                    !new HashSet<string>(identity.RequiredMods, StringComparer.OrdinalIgnoreCase).SetEquals(alternate.RequiredMods))
                    throw UnsupportedPackage("The alternative archive does not contain the same mod identity and dependencies as the primary DLL.");
            }
            finally
            {
                DiscardStaging(staged);
                DiscardStaging(archive);
            }
        }

        private static T OnlyAlternativeDll<T>(IEnumerable<T> entries, Func<T, string> name, Func<T, long> length,
            Func<T, bool> directory, string file) where T : class
        {
            T dll = null;
            string folder = null, dllFolder = null;
            foreach (T entry in entries)
            {
                string path = name(entry);
                if (directory(entry))
                {
                    string candidate = path.TrimEnd('/');
                    if (folder != null || length(entry) != 0 || !SafeAlternativeFolder(candidate))
                        throw UnsupportedPackage("The alternative archive has an ambiguous directory layout.");
                    folder = candidate;
                    continue;
                }
                string[] parts = path.Split('/');
                if (dll != null || length(entry) is <= 0 or > AlternativeInspectionBytes ||
                    parts.Length > 2 || parts[^1] != file || parts.Length == 2 && !SafeAlternativeFolder(parts[0]))
                    throw UnsupportedPackage("The alternative archive is not a single replacement for the primary DLL.");
                dll = entry;
                dllFolder = parts.Length == 2 ? parts[0] : "";
            }
            if (dll == null || folder != null && folder != dllFolder)
                throw UnsupportedPackage("The alternative archive has no unambiguous replacement DLL.");
            return dll;
        }

        private static bool SafeAlternativeFolder(string name) => SafeArchiveSegment(name) ||
            // A localized folder name is only inspected. The proof always writes to a generated staging path.
            name.Length is > 0 and <= 150 && name.All(char.IsLetterOrDigit) && name.Any(c => c > 127);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadCompressedAlternative(string archive, string name, string file, string staged, CancellationToken token)
        {
            using var input = File.OpenRead(archive);
            using var compressed = ArchiveFactory.OpenArchive(input, ReaderOptions.ForExternalStream);
            var format = Path.GetExtension(name).ToLowerInvariant() == ".rar" ? ArchiveType.Rar : ArchiveType.SevenZip;
            if (compressed.Type != format || compressed.IsEncrypted || !compressed.IsComplete)
                throw UnsupportedPackage("The alternative archive is incomplete, encrypted or has a mismatched format.");
            var member = OnlyAlternativeDll(compressed.Entries, DecoderPath, entry => entry.Size, entry => entry.IsDirectory, file);
            using var stream = member.OpenEntryStream();
            StageArchiveEntry(stream, member.Size, unchecked((uint)member.Crc), staged,
                new byte[64 * 1024], token).GetAwaiter().GetResult();
        }

        internal static bool IsPackageArchive(string path) =>
            Path.GetExtension(path)?.ToLowerInvariant() is ".zip" or ".rar" or ".7z";

        internal static string NormalizePackageArchive(string archive, string originalName, CancellationToken token)
        {
            string extension = Path.GetExtension(originalName)?.ToLowerInvariant();
            if (extension == ".zip") return archive;
            if (extension is not (".rar" or ".7z")) throw UnsupportedPackage("Unsupported archive format.");
            _ = EmbeddedDependencies.Load("SharpCompress");
            string normalized = archive + ".normalized.stage";
            try
            {
                ConvertArchive(archive, normalized, extension, token);
                return normalized;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                File.Delete(normalized);
                throw new IOException("The " + extension + " archive could not be verified: " + error.Message, error);
            }
            catch
            {
                File.Delete(normalized);
                throw;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ConvertArchive(string inputPath, string outputPath, string extension, CancellationToken token)
        {
            using var input = File.OpenRead(inputPath);
            if (input.Length < 1 || input.Length > MaxArchiveBytes)
                throw new IOException($"Archive size is outside the supported range (maximum {MaxArchiveBytes:N0} bytes).");
            Span<byte> signature = stackalloc byte[7];
            if (input.Read(signature) != signature.Length ||
                (extension == ".rar" ? !signature.SequenceEqual(new byte[] { 82, 97, 114, 33, 26, 7, 0 }) &&
                    !signature.SequenceEqual(new byte[] { 82, 97, 114, 33, 26, 7, 1 }) :
                    !signature[..6].SequenceEqual(new byte[] { 55, 122, 188, 175, 39, 28 })))
                throw new IOException("The file signature does not match its archive extension.");
            input.Position = 0;
            using var archive = ArchiveFactory.OpenArchive(input, ReaderOptions.ForExternalStream);
            if (archive.Type != (extension == ".rar" ? ArchiveType.Rar : ArchiveType.SevenZip) || archive.IsEncrypted)
                throw new IOException("Encrypted archives or mismatched formats are unsupported.");

            var paths = new ArchivePaths();
            var expected = new Dictionary<string, (bool Directory, long Size, long Crc)>(StringComparer.Ordinal);
            long expanded = 0;
            foreach (var entry in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                string name = DecoderPath(entry);
                paths.Add(name, entry.IsDirectory, entry.Attrib ?? 0);
                if (expected.Count == PackageZipEntryLimit || entry.Size < 0 || entry.Size > MaxExpandedBytes - expanded ||
                    (entry.IsDirectory ? entry.Size != 0 : entry.Size == 0))
                    throw new IOException("The archive exceeds package entry or expansion limits, or contains an empty file.");
                expanded += entry.Size;
                expected.Add(name, (entry.IsDirectory, entry.Size, entry.Crc));
            }
            if (!archive.IsComplete || expanded == 0) throw new IOException("The archive is incomplete or empty.");
            RequireStagingSpace(outputPath, 2 * expanded + NormalizedZipOverhead);

            using var destination = File.Open(outputPath, FileMode.CreateNew);
            using var zip = new ZipArchive(destination, ZipArchiveMode.Create);
            byte[] buffer = new byte[64 * 1024];
            if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
            {
                using var reader = archive.ExtractAllEntries();
                while (reader.MoveToNextEntry()) WriteEntry(reader.Entry, () => reader.OpenEntryStream());
            }
            else
                foreach (var entry in archive.Entries) WriteEntry(entry, entry.OpenEntryStream);

            if (expected.Count != 0) throw new IOException("One or more archive entries were not extracted.");

            void WriteEntry(IEntry entry, Func<Stream> open)
            {
                token.ThrowIfCancellationRequested();
                string name = DecoderPath(entry);
                if (!expected.Remove(name, out var checkedEntry) || checkedEntry.Directory != entry.IsDirectory ||
                    checkedEntry.Size != entry.Size || checkedEntry.Crc != entry.Crc)
                    throw new IOException("Archive entry metadata changed during extraction.");
                var outputEntry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                outputEntry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                if (entry.IsDirectory) return;
                using var source = open();
                using var output = outputEntry.Open();
                long total = 0;
                uint crc = uint.MaxValue;
                int count;
                while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
                {
                    token.ThrowIfCancellationRequested();
                    total += count;
                    if (total > entry.Size) throw ArchivePathError(name, "the entry expanded beyond its declared size");
                    crc = UpdateZipCrc(crc, buffer, count);
                    output.Write(buffer, 0, count);
                }
                if (total != entry.Size || (entry.Crc != 0 && ~crc != unchecked((uint)entry.Crc)))
                    throw ArchivePathError(name, "the entry failed its size or CRC-32 check");
            }
        }

        private static string DecoderPath(IEntry entry)
        {
            if (entry.Key == null || entry.LinkTarget != null || entry.IsEncrypted || entry.IsSplitAfter ||
                entry.VolumeIndexFirst != entry.VolumeIndexLast ||
                ((entry.Attrib.GetValueOrDefault() & 0xf000) == 0xa000))
                throw new IOException("Linked, split, encrypted or unnamed archive entries are unsupported.");
            string name = entry.Key.Replace('\\', '/');
            return entry.IsDirectory && !name.EndsWith("/", StringComparison.Ordinal) ? name + "/" : name;
        }

        internal static async Task<(string File, string Path, ArchiveLayout Layout)> StagePackageArchive(
            string path, string name, CancellationToken token, ArchiveLayout replacing = null, string selectedVariant = null,
            string resourceRoot = null)
        {
            string normalized = NormalizePackageArchive(path, name, token);
            try { return await StageVariantArchive(normalized, token, replacing, selectedVariant, resourceRoot, normalized != path).ConfigureAwait(false); }
            finally { if (normalized != path) File.Delete(normalized); }
        }
    }
}

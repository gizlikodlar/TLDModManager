using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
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

        internal static bool IsContentArchive(string path, bool normalizedArchive = false)
        {
            using var zip = OpenVerifiedZip(path, normalizedArchive: normalizedArchive);
            bool buildInfo = false;
            foreach (var file in zip.Entries)
            {
                if (file.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return false;
                buildInfo |= file.FullName.Equals("buildinfo.json", StringComparison.OrdinalIgnoreCase);
            }
            return buildInfo;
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

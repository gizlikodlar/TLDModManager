using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        private static readonly uint[] ZipCrcTable = BuildZipCrcTable();

        private static uint[] BuildZipCrcTable()
        {
            var table = new uint[256];
            for (uint index = 0; index < table.Length; index++)
            {
                uint crc = index;
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xEDB88320u);
                table[index] = crc;
            }
            return table;
        }

        private static uint UpdateZipCrc(uint crc, byte[] buffer, int count)
        {
            for (int index = 0; index < count; index++)
                crc = ZipCrcTable[(crc ^ buffer[index]) & 0xFF] ^ (crc >> 8);
            return crc;
        }

        private const int PackageZipEntryLimit = 128;
        // Only the internal stored-ZIP conversion uses this space for framing.
        private const int NormalizedZipOverhead = 1024 * 1024;
        // Content containers are validated in place. Their entries never become transaction targets.
        private const int ComponentZipEntryLimit = 256;

        private static ZipArchive OpenVerifiedZip(string path, int entryLimit = PackageZipEntryLimit, bool normalizedArchive = false)
        {
            var stream = File.OpenRead(path);
            try
            {
                ValidateZipHeaders(stream, entryLimit, normalizedArchive ? MaxExpandedBytes + NormalizedZipOverhead : MaxArchiveBytes);
                stream.Position = 0;
                return new ZipArchive(stream);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        private static void ValidateZipHeaders(FileStream stream, int entryLimit, long maximumBytes)
        {
            if (stream.Length < 22 || stream.Length > maximumBytes)
                throw new IOException("ZIP size is outside the supported range.");

            // The end record and its optional comment fit in the final 65,557 bytes.
            var tail = new byte[(int)Math.Min(stream.Length, 22 + ushort.MaxValue)];
            stream.Position = stream.Length - tail.Length;
            using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            if (reader.Read(tail, 0, tail.Length) != tail.Length)
                throw new IOException("The ZIP directory is incomplete.");
            int end = tail.Length - 22;
            while (end >= 0 && (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end)) != 0x06054B50 ||
                BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(end + 20)) != tail.Length - end - 22))
                end--;
            if (end < 0) throw new IOException("The ZIP directory is missing or incomplete.");

            var record = tail.AsSpan(end);
            int entries = BinaryPrimitives.ReadUInt16LittleEndian(record[10..]);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
            long start = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
            long boundary = stream.Length - tail.Length + end;
            if (BinaryPrimitives.ReadUInt32LittleEndian(record[4..]) != 0 ||
                BinaryPrimitives.ReadUInt16LittleEndian(record[8..]) != entries)
                throw UnsupportedPackage("Split ZIP archives are unsupported.");
            if (entries == ushort.MaxValue || size == uint.MaxValue || start == uint.MaxValue)
                throw UnsupportedPackage("ZIP64 directory records are unsupported within the package size limit.");
            if (entries > entryLimit) throw new IOException($"The archive has {entries} entries. The limit for this container is {entryLimit}.");
            if (start + size > boundary) throw new IOException("The ZIP directory is incomplete.");

            long position = start;
            for (int entry = 0; entry < entries; entry++)
            {
                if (position + 46 > start + size) throw new IOException("The ZIP directory is incomplete.");
                stream.Position = position;
                if (reader.ReadUInt32() != 0x02014B50) throw new IOException("Invalid ZIP directory entry.");
                stream.Position = position + 8;
                RejectEncryptedZipEntry(reader.ReadUInt16());
                stream.Position = position + 28;
                int name = reader.ReadUInt16(), extra = reader.ReadUInt16(), comment = reader.ReadUInt16();
                if (reader.ReadUInt16() != 0) throw UnsupportedPackage("Split ZIP archives are unsupported.");
                stream.Position = position + 42;
                long local = reader.ReadUInt32();
                if (local + 30 > start) throw new IOException("Invalid ZIP entry location.");
                stream.Position = local;
                if (reader.ReadUInt32() != 0x04034B50) throw new IOException("Invalid ZIP entry header.");
                stream.Position = local + 6;
                RejectEncryptedZipEntry(reader.ReadUInt16());
                position += 46L + name + extra + comment;
            }
            if (position != start + size) throw new IOException("Invalid ZIP directory size.");
        }

        private static void RejectEncryptedZipEntry(ushort flags)
        {
            if ((flags & 0x2041) != 0)
                throw UnsupportedPackage("Encrypted ZIP entries are unsupported.");
        }
    }
}

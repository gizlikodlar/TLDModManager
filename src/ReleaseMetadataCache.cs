using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        private const int MetadataCapacity = 1152;
        private const int MetadataCharacterBudget = 8 * 1024 * 1024;
        private static int metadataCharacters;
        private const int MaxSavedResponse = 256 * 1024;
        private const long SavedMetadataBudget = 16 * 1024 * 1024;
        private static readonly Dictionary<string, SavedMetadata> savedMetadataWrites = new(StringComparer.Ordinal);
        private sealed class SavedMetadata
        {
            public string Url { get; set; }
            public DateTimeOffset Checked { get; set; }
            public string Body { get; set; }
        }

        private static string SavedMetadataFolder => Path.Combine(Root, "HttpReleaseCache");

        private static string SavedMetadataPath(string url) =>
            Path.Combine(SavedMetadataFolder, Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(url))) + ".json");

        private static (DateTimeOffset Checked, DateTimeOffset Expires, string Body, JsonElement Json)
            ReadSavedMetadata(string url, DateTimeOffset now)
        {
            try
            {
                var file = new FileInfo(SavedMetadataPath(url));
                if (!file.Exists || file.Length > 2 * MaxSavedResponse + 2048 ||
                    file.LastWriteTimeUtc.AddMinutes(5) <= now.UtcDateTime) return default;
                var saved = JsonSerializer.Deserialize<SavedMetadata>(File.ReadAllText(file.FullName));
                if (saved?.Url != url || saved.Checked > now || saved.Checked.AddMinutes(5) <= now ||
                    saved.Body == null || Encoding.UTF8.GetByteCount(saved.Body) > MaxSavedResponse) return default;
                using var document = JsonDocument.Parse(saved.Body);
                return StoreMetadata(url, saved.Body, document.RootElement.Clone(), saved.Checked);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                return default;
            }
        }

        private static void RememberSavedMetadata(string url, string body, DateTimeOffset checkedAt)
        {
            if (Encoding.UTF8.GetByteCount(body) <= MaxSavedResponse && savedMetadataWrites.Count < MetadataCapacity)
                savedMetadataWrites[url] = new SavedMetadata { Url = url, Checked = checkedAt, Body = body };
        }

        internal static async System.Threading.Tasks.Task FlushSavedMetadata()
        {
            await MetadataGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (savedMetadataWrites.Count == 0) return;
                Directory.CreateDirectory(SavedMetadataFolder);
                foreach (var item in savedMetadataWrites.Values)
                {
                    string target = SavedMetadataPath(item.Url);
                    string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(temporary, JsonSerializer.Serialize(item));
                        File.Move(temporary, target, true);
                    }
                    finally { File.Delete(temporary); }
                }
                var files = new List<FileInfo>(new DirectoryInfo(SavedMetadataFolder).EnumerateFiles("*.json"));
                files.Sort((left, right) => right.LastWriteTimeUtc.CompareTo(left.LastWriteTimeUtc));
                long retained = 0;
                for (int i = 0; i < files.Count; i++)
                {
                    retained += files[i].Length;
                    if (i >= MetadataCapacity || retained > SavedMetadataBudget) files[i].Delete();
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            finally
            {
                savedMetadataWrites.Clear();
                MetadataGate.Release();
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        private const int VariantInstructionsLimit = 32 * 1024;
        private static readonly Regex InstalledVariantRule = new(
            @"\bIf you have (?<mod>[A-Za-z0-9_.-]{1,100}) installed, install (?:the )?(?<yes>[A-Za-z0-9 _.-]{1,100}?) version\.\s+If not, (?:install )?(?:the )?(?<no>[A-Za-z0-9 _.-]{1,100}?) version\.",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal readonly record struct VariantInstructions(string Dependency, string WhenInstalled, string Otherwise, bool Dlc);

        private static string ReadArchiveVariantInstructions(ZipArchive archive, Dictionary<string, string> variants,
            CancellationToken token)
        {
            string instructions = null;
            foreach (var entry in archive.Entries)
            {
                if (!entry.Name.Equals("README.txt", StringComparison.OrdinalIgnoreCase) &&
                    !entry.Name.Equals("README.md", StringComparison.OrdinalIgnoreCase)) continue;
                bool insideVariant = false;
                foreach (string folder in variants.Values)
                    insideVariant |= entry.FullName.StartsWith(folder, StringComparison.Ordinal);
                if (insideVariant || entry.Length is <= 0 or > VariantInstructionsLimit) continue;
                if (instructions != null) return null;
                byte[] bytes = new byte[(int)entry.Length];
                using var stream = entry.Open();
                int offset = 0;
                while (offset < bytes.Length)
                {
                    token.ThrowIfCancellationRequested();
                    int count = stream.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0) return null;
                    offset += count;
                }
                if (stream.ReadByte() != -1 || ~UpdateZipCrc(uint.MaxValue, bytes, bytes.Length) != entry.Crc32)
                    return null;
                try { instructions = new UTF8Encoding(false, true).GetString(bytes); }
                catch (DecoderFallbackException) { return null; }
            }
            return instructions;
        }

        internal static VariantInstructions ParseVariantInstructions(string[] options, string instructions)
        {
            if (string.IsNullOrWhiteSpace(instructions) || instructions.Length > VariantInstructionsLimit) return default;
            if (Array.IndexOf(options, "DLC") >= 0 && Array.IndexOf(options, "NoDLC") >= 0 &&
                Regex.IsMatch(instructions, @"\bIf you have (?:TFTFT DLC|Tales from the Far Territory), install [""']?DLC[""']? version\.\s+If not, install (?:the )?(?:regular|No ?DLC) version\.",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                return new(null, "DLC", "NoDLC", true);

            VariantInstructions result = default;
            foreach (Match match in InstalledVariantRule.Matches(instructions))
            {
                string yes = MatchVariantOption(options, match.Groups["yes"].Value);
                string no = MatchVariantOption(options, match.Groups["no"].Value);
                if (yes == null || no == null || yes == no) continue;
                var rule = new VariantInstructions(match.Groups["mod"].Value, yes, no, false);
                if (result != default && result != rule) return default;
                result = rule;
            }
            return result;
        }

        private static string MatchVariantOption(string[] options, string label)
        {
            string result = null;
            foreach (string option in options)
            {
                string name = VariantLabel(option);
                if (!name.Equals(label, StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals(label + " Variant", StringComparison.OrdinalIgnoreCase)) continue;
                if (result != null) return null;
                result = option;
            }
            return result;
        }

        internal static async Task<string> ReadTaggedVariantInstructions(Asset asset, CancellationToken token)
        {
            if (asset.Digest == null || asset.Url == null || asset.Url.IdnHost != "github.com") return null;
            var segments = asset.Url.AbsolutePath.Trim('/').Split('/');
            if (segments.Length != 6 || segments[2] != "releases" || segments[3] != "download" ||
                ReleaseChecks.Repository("https://github.com/" + segments[0] + "/" + segments[1]) == null) return null;
            string tag = Uri.UnescapeDataString(segments[4]);
            if (tag.Length > 100 || !SafeArchiveSegment(tag) || tag.Contains(' ')) return null;
            string url = "https://raw.githubusercontent.com/" + segments[0] + "/" + segments[1] + "/refs/tags/" +
                Uri.EscapeDataString(tag) + "/README.md";

            await MetadataGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var now = DateTimeOffset.UtcNow;
                if (!Metadata.TryGetValue(url, out var cached)) cached = ReadSavedMetadata(url, now);
                if (cached.Expires > now && cached.Json.ValueKind == JsonValueKind.String) return cached.Json.GetString();

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NotFound) return null;

                string instructions = "";
                if (response.IsSuccessStatusCode)
                {
                    if (response.Content.Headers.ContentLength > VariantInstructionsLimit) return null;
                    using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                    byte[] data = new byte[VariantInstructionsLimit + 1];
                    int length = 0;
                    while (length < data.Length)
                    {
                        int count = await source.ReadAsync(data, length, data.Length - length, timeout.Token).ConfigureAwait(false);
                        if (count == 0) break;
                        length += count;
                    }
                    if (length > VariantInstructionsLimit) return null;
                    instructions = new UTF8Encoding(false, true).GetString(data, 0, length);
                }

                string body = JsonSerializer.Serialize(instructions);
                using var document = JsonDocument.Parse(body);
                var saved = RememberMetadata(url, body, document.RootElement.Clone());
                RememberSavedMetadata(url, body, saved);
                return instructions;
            }
            catch (Exception error) when (error is IOException or HttpRequestException or DecoderFallbackException ||
                error is OperationCanceledException && !token.IsCancellationRequested)
            { return null; }
            finally { MetadataGate.Release(); }
        }
    }
}

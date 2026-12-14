using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader.Utils;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        internal static string ImportFolder(ModRow row)
        {
            if (row.Path == null || !row.File.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return null;
            string folder = Path.GetDirectoryName(Path.GetFullPath(row.Path));
            return string.Equals(Path.GetDirectoryName(folder), MelonEnvironment.ModsDirectory,
                StringComparison.OrdinalIgnoreCase) && SafeArchiveSegment(Path.GetFileName(folder)) ? folder : null;
        }

        internal static async Task ImportArchive(ModRow row, ReleaseChecks.Entry entry, CancellationToken token)
        {
            string folder = ImportFolder(row);
            if (folder == null || OwnedArchive(row) != null) throw new IOException("No unmanaged package folder was found.");
            string expected = entry.File.Replace(entry.Version, row.Version, StringComparison.Ordinal);
            string prefix = ReleasePrefix(entry, ModVersion.Parse(entry.Version));
            var releases = await History(entry.Repository, expected, token, prefix).ConfigureAwait(false);
            var matches = releases.FindAll(asset => !asset.Prerelease && ModVersion.Parse(asset.Version) == ModVersion.Parse(row.Version));
            if (matches.Count != 1) throw new IOException("No unique verified publisher archive matches the installed version.");
            var asset = matches[0];
            string archive = await Stage(null, asset, (_, _) => { }, () => { }, token).ConfigureAwait(false);
            ArchiveLayout layout = null;
            try
            {
                var staged = await StageArchive(archive, token, new ArchiveLayout
                    { Folder = Path.GetFileName(folder), Main = row.File }).ConfigureAwait(false);
                layout = staged.Layout;
                VerifyIdentity(row, staged.Path, asset.Version);
                VerifyPublisher(row.Path, staged.Path);
                ValidateImportFiles(folder, layout);
                token.ThrowIfCancellationRequested();
                string mainHash = layout.Files.Find(file => file.Relative == layout.Main).Hash;
                layout.Version = row.Version;
                layout.ArchiveHash = asset.Digest;

                string inventory = Path.Combine(Root, "PackageInventory");
                string sources = Path.Combine(Root, "InstallSources");
                CheckImportPath(Root);
                Directory.CreateDirectory(inventory);
                Directory.CreateDirectory(sources);
                CheckImportPath(inventory);
                CheckImportPath(sources);
                string receipt = Path.Combine(inventory, layout.Folder + ".json");
                string source = Path.Combine(sources, mainHash + ".txt");
                string[] sourceLines = { entry.Repository, expected, prefix, "False" };
                bool wroteSource = false;
                string draft = receipt + "." + Guid.NewGuid().ToString("N") + ".tmp";
                string sourceDraft = source + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    if (File.Exists(receipt)) throw new IOException("An ownership record already exists for this folder.");
                    if (File.Exists(source))
                    {
                        CheckImportPath(source);
                        var previous = File.ReadAllLines(source);
                        if (previous.Length < 4 || !string.Equals(previous[0], sourceLines[0], StringComparison.OrdinalIgnoreCase) ||
                            previous[1] != expected || previous[2] != prefix || previous[3] != "False" ||
                            (previous.Length > 4 && previous[4].Length != 0))
                            throw new IOException("The existing source receipt conflicts with the publisher archive.");
                    }
                    else
                    {
                        File.WriteAllLines(sourceDraft, sourceLines);
                        File.Move(sourceDraft, source);
                        wroteSource = true;
                    }
                    File.WriteAllText(draft, JsonSerializer.Serialize(new
                    {
                        layout.Folder, layout.Main, layout.Version, layout.ArchiveHash,
                        Files = layout.Files.ConvertAll(file => new { file.Relative, file.Hash })
                    }));
                    ValidateImportFiles(folder, layout);
                    File.Move(draft, receipt);
                }
                catch
                {
                    if (wroteSource) File.Delete(source);
                    throw;
                }
                finally { File.Delete(draft); File.Delete(sourceDraft); }
            }
            finally
            {
                if (layout != null)
                    foreach (var file in layout.Files) File.Delete(file.Staged);
                File.Delete(archive);
            }
        }

        internal static void ValidateImportFiles(string folder, ArchiveLayout layout)
        {
            CheckImportPath(Path.GetDirectoryName(folder));
            CheckImportPath(folder);
            var expected = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in layout.Files) expected.Add(file.Relative, file.Hash);
            string settings = Path.ChangeExtension(layout.Main, ".json");
            CheckDirectory(folder);
            if (expected.Count != 0) throw new IOException("Installed package files are missing.");

            void CheckDirectory(string directory)
            {
                foreach (string path in Directory.EnumerateFileSystemEntries(directory))
                {
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Package links are unsupported.");
                    if ((attributes & FileAttributes.Directory) != 0) { CheckDirectory(path); continue; }
                    string relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
                    if (expected.Remove(relative, out string hash))
                    {
                        if (Digest(path) != hash) throw new IOException("Installed file differs from the published archive: " + relative);
                    }
                    else if (!string.Equals(relative, settings, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Unowned file prevents import: " + relative);
                }
            }
        }

        private static void CheckImportPath(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked package or receipt paths are unsupported.");
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private void AddWork<T>(Func<CancellationToken, Task<T>> work, Action<T> finish, Action<T> discard = null)
        {
            int request = ++addRequest;
            var token = shutdown.Token;
            addBusy = true;
            addMessage = "";
            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await work(token);
                    operationEvents.Enqueue(() =>
                    {
                        if (request != addRequest) { discard?.Invoke(result); return; }
                        addBusy = false;
                        finish(result);
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        if (request != addRequest) return;
                        addBusy = false;
                        addMessage = FriendlyError(error);
                        LoggerInstance.Warning("Add Mod: " + error.Message);
                    });
                }
            });
        }

        private void ReadFileForInstall()
        {
            var inventory = new List<ModRow>(rows);
            AddWork(async token =>
            {
                string path = DllPackage.PickDll(includeZip: true, cancellation: token);
                if (path.Length == 0) return default;
                if (Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("ZIP packages require manual installation.");
                return await StageInstall(Path.GetFileName(path), DllPackage.ManualAsset(path), "Local file", inventory, token);
            }, AcceptDraft, DiscardInstall);
        }

        private void FindInstallAssets()
        {
            var repo = ReleaseChecks.Repository(addRepository);
            if (repo == null) { addMessage = "Enter a GitHub repository URL."; return; }
            addAssets = null;
            addReleases = null;
            AddWork(token => DllPackage.AssetNames(repo, "", false, token), assets =>
            {
                fetchedRepository = repo;
                addAssets = assets;
                selectedAsset = null;
            });
        }

        private void FindInstallReleases()
        {
            string repo = fetchedRepository, file = selectedAsset;
            addReleases = null;
            addScroll = UnityEngine.Vector2.zero;
            AddWork(token => DllPackage.History(repo, file, token), releases =>
            {
                releases.Sort((left, right) => ReleaseChecks.Parse(right.Version).CompareTo(ReleaseChecks.Parse(left.Version)));
                addReleases = releases;
                if (releases.Count == 0) addMessage = "No verifiable stable release for this DLL.";
            });
        }

        private void LoadCatalog()
        {
            catalog = null;
            AddWork(async token =>
            {
                var list = await ReleaseChecks.ReadCatalog(token);
                var entries = new List<ReleaseChecks.Entry>();
                var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in list)
                    if (!string.IsNullOrWhiteSpace(item.Name) &&
                        known.Add(item.Repository + "|" + item.File + "|" + item.Version + "|" +
                            (string.IsNullOrEmpty(item.File) ? item.Name : "")))
                        entries.Add(item);
                entries.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
                return entries;
            }, entries =>
            {
                catalog = entries;
                if (entries.Count == 0) addMessage = "No catalog entries could be loaded.";
            });
        }

        private void PrepareCatalogInstall(ReleaseChecks.Entry entry)
        {
            var inventory = new List<ModRow>(rows);
            AddWork(async token =>
            {
                var releases = await DllPackage.History(entry.Repository, entry.File, token);
                var version = ReleaseChecks.Parse(entry.Version);
                var matches = releases.FindAll(asset => ReleaseChecks.Parse(asset.Version) == version);
                if (matches.Count != 1) throw new IOException("The catalog release does not identify one verifiable DLL.");
                return await StageInstall(entry.File, matches[0], entry.Repository, inventory, token);
            }, AcceptDraft, DiscardInstall);
        }

        private void LoadRemoved()
        {
            removedPackages = null;
            AddWork(_ =>
            {
                var items = new List<RemovedPackage>();
                string root = Path.Combine(DllPackage.Root, "Uninstalled");
                if (!Directory.Exists(root)) return Task.FromResult(items);
                foreach (string folder in Directory.EnumerateDirectories(root))
                {
                    try
                    {
                        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                        string hash = File.ReadAllText(Path.Combine(folder, "sha256.txt")).Trim();
                        foreach (string file in Directory.EnumerateFiles(folder, "*.dll"))
                        {
                            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                            var asset = DllPackage.ManualAsset(file);
                            if (asset.Digest != hash) continue;
                            using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(file);
                            foreach (var attribute in assembly.CustomAttributes)
                                if (attribute.AttributeType.FullName == "MelonLoader.MelonInfoAttribute" &&
                                    attribute.ConstructorArguments.Count >= 3)
                                    items.Add(new RemovedPackage(Path.GetFileName(file), file, hash,
                                        attribute.ConstructorArguments[1].Value as string, asset.Version, Directory.GetCreationTimeUtc(folder)));
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException)
                    {
                        // Ignore incomplete or corrupt backups.
                    }
                }
                items.Sort((left, right) => right.Archived.CompareTo(left.Archived));
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                items.RemoveAll(item => !seen.Add(item.File + "|" + item.Version + "|" + item.Hash));
                return Task.FromResult(items);
            }, items => removedPackages = items);
        }

        private void PrepareInstall(string file, DllPackage.Asset asset, string origin)
        {
            var inventory = new List<ModRow>(rows);
            AddWork(token => StageInstall(file, asset, origin, inventory, token), AcceptDraft, DiscardInstall);
        }

        private async Task<InstallDraft> StageInstall(string file, DllPackage.Asset asset, string origin, List<ModRow> inventory, CancellationToken token)
        {
            DllPackage.InstallTarget(file);
            string path = await DllPackage.Stage(null, asset, (_, _) => { }, () => { }, token);
            try
            {
                var identity = DllPackage.InspectInstall(path, asset.Version, inventory);
                return new InstallDraft(file, path, asset.Digest, identity, origin);
            }
            catch
            {
                DropDraft(path);
                throw;
            }
        }

        private void DiscardInstall(InstallDraft item)
        {
            if (item.Path != null) DropDraft(item.Path);
        }

        private void AcceptDraft(InstallDraft item)
        {
            if (item.Path == null) return;
            if (newInstalls.Exists(other => SameName(other.File, item.File) ||
                SameName(other.Identity.Assembly, item.Identity.Assembly) || SameName(other.Identity.Name, item.Identity.Name)))
            {
                DropDraft(item.Path);
                addMessage = "An installation is already queued for this mod.";
                return;
            }
            ShowAdd(AddPage.Review);
            draftInstall = item;
        }

        private void CollectInstallOperations(List<object> operations)
        {
            foreach (var item in newInstalls)
            {
                try
                {
                    var identity = DllPackage.InspectInstall(item.Path, item.Identity.Version, rows);
                    if (Array.Exists(identity.RequiredMods, dependency => rows.Exists(row =>
                        (removals.Contains(row) || (toggles.TryGetValue(row, out var motion) && !motion.Target)) &&
                        row.Path != null && DllPackage.HasAssemblyName(row.Path, dependency))))
                        throw new IOException("A required mod is pending removal or disable.");
                    string repo = ReleaseChecks.Repository("https://github.com/" + item.Origin);
                    operations.Add(DllPackage.InstallOperation(item.File, item.Path, item.Hash, repo));
                }
                catch (Exception error)
                {
                    LoggerInstance.Warning($"{item.Identity.Name}: {error.Message}");
                    DropDraft(item.Path);
                }
            }
            DiscardInstall(draftInstall);
        }
    }
}

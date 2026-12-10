using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private readonly Dictionary<ModRow, string> rowMessages = new();
        private readonly ConcurrentQueue<Action> operationEvents = new();
        private readonly Dictionary<ModRow, ReleaseChecks.Result> sources = new();
        private readonly Queue<(ModRow Row, DllPackage.Asset Asset)> queuedTransfers = new();
        private readonly Dictionary<ModRow, (string Path, string Hash)> staged = new();
        private readonly Dictionary<ModRow, DllPackage.Asset> attempts = new();
        private Task activeTransfer;
        private bool restartRequested;
        private VersionItem[] historyVersions;
        private int historyRequest;
        private ModRow connectionRow;
        private string connectionInput = "";
        private string connectionMessage = "";
        private int connections;
        private string assetInput = "", prefixInput = "";
        private bool prereleaseInput, editing, picking;
        private ReleaseChecks.SourceOptions displayedOptions;
        private List<string> assetChoices;
        private ModRow unconfirmedRow;
        private string unconfirmedVersion;

        private void CompleteOperations()
        {
            while (operationEvents.TryDequeue(out var action)) action();
            if (activeTransfer == null && queuedTransfers.Count > 0)
            {
                var job = queuedTransfers.Dequeue();
                StartTransfer(job.Row, job.Asset);
            }
        }

        private void RecordSource(ReleaseChecks.Result result)
        {
            var row = result.Row;
            if (result.Repository == null)
            {
                LoggerInstance.Msg($"{row.Name}: {result.Method}.");
                return;
            }
            sources[row] = result;
            if (connectionRow == row && !editing) displayedOptions = ReleaseChecks.Options(row);
            if (result.Assets.Count == 0) return;
            Version installed = ReleaseChecks.Parse(row.Version);
            Version latest = installed;
            string available = row.Version;
            foreach (var item in result.Assets)
                if (ReleaseChecks.Parse(item.Version) > latest)
                {
                    latest = ReleaseChecks.Parse(item.Version);
                    available = item.Version;
                }
            var versions = latest > installed ? new[]
            {
                new VersionItem(available, "GitHub release", false, true), new VersionItem(row.Version, "", true, false)
            } : new[] { new VersionItem(row.Version, "", true, true) };
            releases[row] = new ReleaseInfo(latest > installed ? ReleaseStatus.Available : ReleaseStatus.Current, versions);
            LoggerInstance.Msg($"{row.Name}: {result.Method} ({result.Repository}), {result.Assets.Count} verified-metadata release assets.");
        }

        private bool CanManage(ModRow row) => DllPackage.Supports(row);

        private bool CanQueueDisable(ModRow row)
        {
            try
            {
                if (DllPackage.CanDisable(row, rows)) return true;
                LoggerInstance.Warning($"{row.Name} is required by an enabled mod.");
            }
            catch (Exception error) { LoggerInstance.Warning(error.Message); }
            return false;
        }

        private float DrawConnection(ModRow row, Rect popup)
        {
            if (connectionRow != row)
            {
                connectionRow = row;
                editing = false;
                connectionMessage = "";
            }
            float x = popup.x + 26, y = popup.y + 64, width = popup.width - 52;
            bool linked = displayedOptions.Repository != null;
            var edit = new Rect(x, y, width * .46f, 36);
            var disconnect = new Rect(x + width * .46f, y, width * .25f, 36);
            var manual = new Rect(x + width * .71f, y, width * .29f, 36);
            Text(edit, linked ? "Edit Repository" : "Connect Repository", 21, Green);
            if (connections == 0 && Click(edit, "Configure GitHub releases"))
            {
                var settings = displayedOptions;
                connectionInput = settings.Repository == null ? "" : "https://github.com/" + settings.Repository;
                assetInput = settings.Asset;
                prefixInput = settings.TagPrefix;
                prereleaseInput = settings.Prereleases;
                editing = !editing; repositoryField = 0;
                connectionMessage = "";
            }
            if (linked)
            {
                Text(disconnect, "Disconnect", 19, Muted);
                if (connections == 0 && releaseCheck == null && Click(disconnect, "Remove online tracking for this DLL"))
                    Disconnect(row);
            }
            Text(manual, picking ? "Selecting…" : "Manual Update", 19, Green, alignment: TextAnchor.MiddleRight);
            if (!picking && !removals.Contains(row) && !staged.ContainsKey(row) && !Busy(row) && Click(manual, "Choose a replacement DLL from this PC"))
                BeginManual(row, null);

            if (!editing)
            {
                string message = connectionMessage;
                if (message.Length == 0 && transfers.TryGetValue(row, out var transfer) && transfer.Phase == TransferPhase.Failed)
                    message = transfer.Error ?? "Transfer failed.";
                if (message.Length == 0) return 41;
                DrawMessage(new Rect(x, y + 36, width, 42), message, ErrorColor);
                return 76;
            }

            y += 40;
            Text(new Rect(x, y, 150, 33), "GitHub URL", 18, Muted);
            string previousUrl = connectionInput, previousPrefix = prefixInput;
            bool previousPrereleases = prereleaseInput;
            connectionInput = RepositoryField(1, new Rect(x + 150, y, width - 150, 33), connectionInput, 200);
            y += 37;
            Text(new Rect(x, y, 150, 33), "Release DLL", 18, Muted);
            assetInput = RepositoryField(2, new Rect(x + 150, y, width - 266, 33), assetInput, 150);
            var browse = new Rect(x + width - 108, y, 108, 33);
            Text(browse, assetChoices == null ? "Find DLLs" : "Next DLL", 18, Green);
            if (connections == 0 && Click(browse, "Select a DLL from this repository")) SelectAsset();
            y += 37;
            Text(new Rect(x, y, 150, 33), "Tag prefix", 18, Muted);
            prefixInput = RepositoryField(3, new Rect(x + 150, y, width - 150, 33), prefixInput, 80);
            y += 37;
            prereleaseInput = GUI.Toggle(new Rect(x, y, width / 2, 36), prereleaseInput, "Include pre-releases");
            if (connectionInput != previousUrl || prefixInput != previousPrefix || prereleaseInput != previousPrereleases)
                assetChoices = null;
            var save = new Rect(x + width / 2, y, width / 2, 36);
            Text(save, connections > 0 ? "Verifying…" : "Verify & Save", 20, Green, alignment: TextAnchor.MiddleRight);
            if (connections == 0 && releaseCheck == null && Click(save, "Verify the installed DLL against this release stream"))
                Connect(row, connectionInput, assetInput, prefixInput, prereleaseInput);
            DrawMessage(new Rect(x, y + 37, width, 42), connectionMessage, ErrorColor);
            return 225;
        }

        private void SelectAsset()
        {
            if (assetChoices?.Count > 0)
            {
                assetInput = assetChoices[(assetChoices.IndexOf(assetInput) + 1) % assetChoices.Count];
                return;
            }
            string repo = ReleaseChecks.Repository(connectionInput);
            if (repo == null) { connectionMessage = "Enter a GitHub repository URL first."; return; }
            string prefix = prefixInput.Trim();
            bool prereleases = prereleaseInput;
            var row = connectionRow;
            var token = shutdown.Token;
            connections++;
            _ = Task.Run(async () =>
            {
                try
                {
                    var choices = await DllPackage.AssetNames(repo, prefix, prereleases, token);
                    operationEvents.Enqueue(() =>
                    {
                        connections--;
                        if (row != connectionRow || !editing) return;
                        assetChoices = choices.Count > 0 ? choices : null;
                        connectionMessage = choices.Count == 0 ? "No DLL assets matched this release filter." : "";
                        if (choices.Count > 0 && !choices.Contains(assetInput)) assetInput = choices[0];
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        connections--;
                        if (row == connectionRow) connectionMessage = FriendlyError(error);
                    });
                }
            });
        }

        private void Disconnect(ModRow row)
        {
            try
            {
                ReleaseChecks.Disconnect(row);
                displayedOptions = ReleaseChecks.Options(row);
                sources.Remove(row);
                releases.Remove(row);
                editing = false;
                LoadHistory(row);
                LoggerInstance.Msg($"{row.Name}: repository disconnected.");
            }
            catch (Exception error) { connectionMessage = FriendlyError(error); }
        }

        private void BeginManual(ModRow row, string path)
        {
            var token = shutdown.Token;
            picking = true;
            _ = Task.Run(() =>
            {
                try
                {
                    string selected = path ?? DllPackage.PickDll(cancellation: token);
                    var asset = selected.Length == 0 ? default : DllPackage.ManualAsset(selected);
                    operationEvents.Enqueue(() =>
                    {
                        picking = false;
                        if (asset.Digest == null || Busy(row) || staged.ContainsKey(row)) return;
                        QueueTransfer(row, asset);
                        if (history == row) history = null;
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() => { picking = false; connectionMessage = FriendlyError(error); });
                }
            });
        }

        private void Connect(ModRow row, string address, string asset, string prefix, bool prereleases)
        {
            connections++;
            var token = shutdown.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await ReleaseChecks.Connect(row, address, asset, prefix, prereleases, token);
                    operationEvents.Enqueue(() =>
                    {
                        connections--;
                        editing = false;
                        RecordSource(result);
                        if (history == row) LoadHistory(row);
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        connections--;
                        if (connectionRow == row) connectionMessage = FriendlyError(error);
                        LoggerInstance.Warning($"{row.Name} source: {error.Message}");
                    });
                }
            });
        }

        private void LoadHistory(ModRow row)
        {
            historyVersions = null;
            int request = ++historyRequest;
            sources.TryGetValue(row, out var source);
            var remote = source.Assets ?? new List<DllPackage.Asset>();
            _ = Task.Run(() =>
            {
                try
                {
                    var installed = ReleaseChecks.Parse(row.Version);
                    Version latest = installed;
                    foreach (var item in remote)
                        if (ReleaseChecks.Parse(item.Version) > latest) latest = ReleaseChecks.Parse(item.Version);
                    var versions = new SortedDictionary<Version, VersionItem>();
                    foreach (var item in remote)
                        versions[ReleaseChecks.Parse(item.Version)] = new VersionItem(item.Version,
                            item.CatalogCompatible ? "GitHub release" : "GitHub release � compatibility unconfirmed", false,
                            ReleaseChecks.Parse(item.Version) == latest);
                    foreach (var item in DllPackage.Backups(row))
                        versions[ReleaseChecks.Parse(item.Version)] = new VersionItem(item.Version, "Local backup", false,
                            ReleaseChecks.Parse(item.Version) == latest);
                    if (installed != null) versions[installed] = new VersionItem(row.Version, "", true, installed == latest);
                    var result = new List<VersionItem>(versions.Values);
                    result.Reverse();
                    string installedHash = DllPackage.Digest(row.Path);
                    foreach (var item in DllPackage.Backups(row))
                        if (ReleaseChecks.Parse(item.Version) == installed && item.Digest != installedHash)
                        {
                            result.Insert(1, new VersionItem(item.Version, "Local backup", false, false));
                            break;
                        }
                    operationEvents.Enqueue(() =>
                    {
                        if (request == historyRequest && history == row) historyVersions = result.ToArray();
                    });
                }
                catch (Exception error) { operationEvents.Enqueue(() => LoggerInstance.Warning("Version history: " + error.Message)); }
            });
        }

        private string Latest(ModRow row) => releases.TryGetValue(row, out var info) && info.Status == ReleaseStatus.Available
            ? info.Versions[0].Version : null;

        private bool HasUpdate()
        {
            foreach (var row in rows)
                if (CanUpdateAll(row)) return true;
            return false;
        }

        private bool CanDownload(ModRow row, string version) =>
            version != null && sources.TryGetValue(row, out var source) && source.Assets.Exists(asset =>
                !asset.CatalogBlocked && ReleaseChecks.Parse(asset.Version) == ReleaseChecks.Parse(version));

        private bool CanUpdateAll(ModRow row)
        {
            return Latest(row) is string version && !removals.Contains(row) && !staged.ContainsKey(row) &&
                !Busy(row) && sources.TryGetValue(row, out var source) &&
                source.Assets.Exists(asset => asset.CatalogCompatible && ReleaseChecks.Parse(asset.Version) == ReleaseChecks.Parse(version));
        }

        private void UpdateAll()
        {
            foreach (var row in rows)
                if (CanUpdateAll(row)) BeginTransfer(row, Latest(row), false);
        }

        private bool Busy(ModRow row) =>
            transfers.TryGetValue(row, out var transfer) && transfer.Phase is TransferPhase.Downloading or TransferPhase.Verifying;

        private void BeginTransfer(ModRow row, string version, bool localFirst)
        {
            if (version == null || !CanManage(row) || removals.Contains(row) || staged.ContainsKey(row) || Busy(row)) return;
            var desired = ReleaseChecks.Parse(version);
            string installedHash = localFirst ? DllPackage.Digest(row.Path) : null;
            DllPackage.Asset asset = localFirst
                ? DllPackage.Backups(row).Find(item => ReleaseChecks.Parse(item.Version) == desired && item.Digest != installedHash)
                : default;
            if (asset.Digest == null && sources.TryGetValue(row, out var source)) asset = source.Assets.Find(item => ReleaseChecks.Parse(item.Version) == desired && item.Digest != installedHash);
            if (asset.Digest == null || (asset.Backup == null && asset.CatalogBlocked)) return;
            if (asset.Backup == null && !asset.CatalogCompatible &&
                (unconfirmedRow != row || unconfirmedVersion != version))
            {
                unconfirmedRow = row;
                unconfirmedVersion = version;
                return;
            }
            unconfirmedRow = null;
            unconfirmedVersion = null;
            QueueTransfer(row, asset);
        }

        private void RetryTransfer(ModRow row)
        {
            if (attempts.TryGetValue(row, out var asset)) QueueTransfer(row, asset);
        }

        private void QueueTransfer(ModRow row, DllPackage.Asset asset)
        {
            attempts[row] = asset;
            transfers[row] = new TransferView(TransferPhase.Downloading, 0, asset.Size, null);
            queuedTransfers.Enqueue((row, asset));
        }

        private void StartTransfer(ModRow row, DllPackage.Asset asset)
        {
            var token = shutdown.Token;
            var inventory = row.State == ModState.FailedToLoad ? new List<ModRow>(rows) : null;
            activeTransfer = Task.Run(async () =>
            {
                try
                {
                    string path = await DllPackage.Stage(row, asset, (received, total) => operationEvents.Enqueue(() =>
                    {
                        transfers[row] = new TransferView(TransferPhase.Downloading, received, total, null);
                    }), () => operationEvents.Enqueue(() =>
                    {
                        transfers[row] = new TransferView(TransferPhase.Verifying, 0, null, null);
                    }), token, inventory);
                    operationEvents.Enqueue(() =>
                    {
                        staged[row] = (path, asset.Digest);
                        transfers[row] = new TransferView(TransferPhase.Ready, asset.Size, asset.Size, null);
                        activeTransfer = null;
                        LoggerInstance.Msg($"{row.Name}: verified SHA-256 {asset.Digest}. Pending Restart.");
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        activeTransfer = null;
                        transfers[row] = new TransferView(TransferPhase.Failed, 0, null, FriendlyError(error));
                        LoggerInstance.Warning($"{row.Name} transfer: {error.Message}");
                    });
                }
            });
        }

        private void CancelTransfer(ModRow row)
        {
            if (!staged.TryGetValue(row, out var item)) return;
            try { File.Delete(item.Path); }
            catch (IOException error) { LoggerInstance.Warning(error.Message); return; }
            staged.Remove(row);
            transfers.Remove(row);
            attempts.Remove(row);
        }

        private void RestartGame()
        {
            restartRequested = true;
            Application.Quit();
        }

        private void ApplyOnExit()
        {
            var operations = new List<object>();
            foreach (var row in rows)
            {
                if (removals.Contains(row))
                {
                    try { if (CanQueueDisable(row)) operations.Add(DllPackage.RemoveOperation(row)); }
                    catch (Exception error) { LoggerInstance.Error(row.Name + ": " + error.Message); }
                    continue;
                }
                bool current = IsEnabled(row);
                bool target = toggles.TryGetValue(row, out var motion) ? motion.Target : current;
                if (!staged.TryGetValue(row, out var item) && current == target) continue;
                try
                {
                    if (current && !target && !CanQueueDisable(row)) target = current;
                    if (!current && target && !DllPackage.CanEnable(row, rows))
                        throw new IOException("A required assembly is disabled or missing.");
                    if (current != target || item.Path != null)
                        operations.Add(DllPackage.CreateOperation(row, current, target, item.Path, item.Hash));
                }
                catch (Exception error) { LoggerInstance.Error($"{row.Name}: could not prepare file operation: {error.Message}"); }
            }
            CollectInstallOperations(operations);
            if (operations.Count == 0) return;
            try
            {
                DllPackage.Schedule(operations, restartRequested);
                LoggerInstance.Msg($"{operations.Count} package operations scheduled for after game exit.");
            }
            catch (Exception error) { LoggerInstance.Error("Could not schedule package operations: " + error.Message); }
        }
    }
}




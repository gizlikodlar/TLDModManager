using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Mono.Cecil;
using TldModManager;

internal static class RepositoryConnectionTests
{
    private static int passed;

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
        passed++;
    }

    private static void Reject(Action action, string name)
    {
        try { action(); }
        catch (IOException) { Check(true, name); return; }
        throw new Exception(name);
    }

    public static int Main(string[] args)
    {
        try { Run(args); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void Run(string[] args)
    {
        var installed = ModVersion.Parse("1.1.0-test.1");
        Check(ModVersion.Parse("1.1.0") > installed, "Selecting Bad stable is an upgrade from test.1");
        Check(ModVersion.Parse("1.1.0-test.10") > ModVersion.Parse("1.1.0-test.2"), "numeric prerelease ordering");
        Check(ModVersion.Parse("1.1.0-alpha.beta") > ModVersion.Parse("1.1.0-alpha.1"), "letters sort above numeric identifiers");
        Check(ModVersion.Parse("1.1.0-alpha.1") > ModVersion.Parse("1.1.0-alpha"), "longer prerelease sorts higher");
        Check(ModVersion.Parse("v1.1.0+build.1") == ModVersion.Parse("1.1.0+build.2"), "build metadata does not affect precedence");
        Check(ModVersion.Parse("1.1.0-test.01") == null, "invalid numeric prerelease rejected");
        Check(ModVersion.Parse("1.1.0.0") == ModVersion.Parse("1.1.0"), "legacy four-part version remains supported");
        VerifyLoaderVersionSemantics();
        VerifyAlternativeFolderNames();
        VerifyTargetGameEvidence();
        VerifyPublishedSourceIdentity();
        VerifyPublisherReleaseInitialization();
        VerifyRestartOutcomes();
        Check(ReleaseChecks.CanReviewConnection(true, false, installed), "missing installed version can be reviewed");
        Check(!ReleaseChecks.CanReviewConnection(true, true, installed), "same-version hash mismatch cannot take fallback");
        Check(!ReleaseChecks.CanReviewConnection(false, false, installed), "protected package cannot take fallback");
        Check(!ReleaseChecks.CanReviewConnection(true, false, null), "unknown installed version cannot take fallback");

        const string managerRepository = "gizlikodlar/TLDModManager";
        var managerRow = new ModRow("TLD Mod Manager", "1.4.1", "TldModManager.dll", ModState.Enabled, null);
        var managerEntry = new ReleaseChecks.Entry(managerRepository, managerRow.File, managerRow.Name, "1.4.2",
            null, null, Eligible: true, Blocked: false, Author: "gizlikodlar", Dependencies: Array.Empty<string>(),
            SingleDll: false, Status: null, RequiresMultipleFiles: true);
        Check(!ReleaseChecks.MatchesManualPackage(managerEntry, managerRow, managerRepository),
            "official Manager can verify its dedicated DLL update despite the catalog package classification");
        const string otherRepository = "example/OtherMod";
        Check(ReleaseChecks.MatchesManualPackage(managerEntry with { Repository = otherRepository }, managerRow, otherRepository),
            "a matching DLL name from another repository does not bypass the manual package classification");
        var otherRow = new ModRow("Other Mod", "1.0.0", "OtherMod.dll", ModState.Enabled, null);
        Check(ReleaseChecks.MatchesManualPackage(managerEntry with { File = otherRow.File, Name = otherRow.Name },
            otherRow, managerRepository), "another mod in the official repository remains subject to the catalog classification");

        var folder = Path.Combine(Path.GetTempPath(), "TldRepositoryTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var loader = MelonLoader.LoaderConfig.Current.Loader;
        loader.GetType().GetProperty("BaseDirectory").SetValue(loader, folder);
        try
        {
            VerifyNotificationDismissal(folder);
            VerifyPersistentNotificationLifecycle(folder);
            VerifyRestartLifecycle(folder);
            VerifyComponentCatalogs(folder);
            VerifyRetainedPlanSelection(folder);
            VerifyStartupDependencySelection(folder);
            VerifyOwnedStandaloneSuccessor(folder);
            VerifyStoredSourceWithLegacyReceipt(folder);
            VerifyActivePluginReceipt(folder, args[0]);
            VerifyCatalogDetectionWithoutPublishedHash(folder);
            var local = MakeFixture(folder, args[0], "local", "SelectingBad", "Selecting Bad", "1.1.0-test.1", "TestAuthor");
            var stable = MakeFixture(folder, args[0], "stable", "SelectingBad", "Selecting Bad", "1.1.0", "TestAuthor");
            var wrong = MakeFixture(folder, args[0], "wrong", "OtherMod", "Other Mod", "1.1.0", "TestAuthor");
            var author = MakeFixture(folder, args[0], "author", "SelectingBad", "Selecting Bad", "1.1.0", "OtherAuthor");
            var row = new ModRow("Selecting Bad", "1.1.0-test.1", "SelectingBad.dll", ModState.Enabled, local);
            var url = new Uri("https://github.com/example/selecting-bad/releases/download/v1.1.0/SelectingBad.dll");
            var asset = new DllPackage.Asset("1.1.0", DllPackage.Digest(stable), url,
                new FileInfo(stable).Length, stable);
            var candidate = ReleaseChecks.SelectConnectionCandidate(new List<DllPackage.Asset>
            {
                asset with { Version = "1.0.0" },
                asset with { Version = "1.2.0", Digest = null },
                asset
            });
            Check(candidate.Version == "1.1.0", "selects newest hash-bearing candidate");
            DllPackage.VerifyIdentity(row, stable, candidate.Version);
            DllPackage.VerifyPublisher(local, stable);
            Check(true, "same publisher and identity verified across test and stable DLLs");
            Reject(() => DllPackage.VerifyIdentity(row, wrong, candidate.Version), "wrong repository DLL identity rejected");
            Reject(() => DllPackage.VerifyPublisher(local, author), "wrong DLL author rejected");
            Reject(() => DllPackage.VerifyIdentity(row, stable, row.Version), "tag and DLL version mismatch rejected");
            VerifyInstallationConfirmation(stable);
            VerifyDependencyIdentity(stable, wrong, folder);
            VerifyCatalogPluginProjections(asset);
            VerifyPackagePlanEvidence();
            VerifyStandaloneOwnershipRecheck(folder);
            VerifyContentArchives(folder);
            VerifyRetainedVariant(folder, asset);
            if (args.Length > 1)
            {
                AuditCatalogDependencies(args[1]);
                VerifyDependencyCatalogComparison(args[1]);
            }
        }
        finally
        {
            File.Delete(Path.Combine(folder, "local.dll"));
            File.Delete(Path.Combine(folder, "stable.dll"));
            File.Delete(Path.Combine(folder, "wrong.dll"));
            File.Delete(Path.Combine(folder, "author.dll"));
            File.Delete(Path.Combine(folder, "RequiredContent.modcomponent"));
            foreach (string name in new[] { "Fixture.modcomponent", "content.zip", "wrapped.zip", "wrapped.zip.content.stage", "variant.stage",
                "restart-False.json", "restart-True.json", "MainMenuReady.txt", "catalog.modcomponent" })
                File.Delete(Path.Combine(folder, name));
            File.Delete(Path.Combine(folder, "dependency-notifications.json"));
            File.Delete(Path.Combine(folder, "persistent-notifications.json"));
            Directory.Delete(folder);
        }
        Console.WriteLine($"{passed}/{passed} passed");
    }

    private static void VerifyOwnedStandaloneSuccessor(string folder)
    {
        const string file = "EvidenceFixture.dll", repository = "owner/evidence";
        string mods = Path.Combine(folder, "Mods");
        string ownership = Path.Combine(DllPackage.Root, "PackageInventory");
        string userData = Path.GetDirectoryName(DllPackage.Root);
        bool hadUserData = Directory.Exists(userData);
        string path = Path.Combine(mods, file);
        string receipt = Path.Combine(ownership, "single-" + file + ".json");
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(ownership);
        File.WriteAllText(path, "the installed package bytes");
        try
        {
            string oldHash = DllPackage.Digest(path), newHash = new string('B', 64);
            var row = new ModRow("Evidence Fixture", "1.0.0", file, ModState.Enabled, path)
                { RepositoryIdentity = new Inventory.RepositoryIdentity("EvidenceFixture", "Historical Author") };
            var member = new DllPackage.ManagedPackageMember(file, "EntryPoint", new FileInfo(path).Length, oldHash);
            var manifest = new DllPackage.ManagedPackageManifest(1, new string('A', 64), row.Version, new[] { member })
                { PublishedTag = "v1.0.0" };
            File.WriteAllText(receipt, JsonSerializer.Serialize(manifest));
            var prior = new ReleaseChecks.SourceOptions(repository, file, "", false);
            var release = new ReleaseChecks.Entry(repository, file, row.Name, "1.1.0", null, null, true, false, "Current Author",
                Array.Empty<string>(), true, null, "v1.1.0")
            {
                UnifiedId = "proven-track", InspectedAssetAssembly = "EvidenceFixture", GitHubDigest = newHash,
                PackageMembership = "singleReleaseAsset",
                UnifiedReleaseAsset = new("1.1.0", newHash, new Uri($"https://github.com/{repository}/releases/download/v1.1.0/{file}"),
                    1000, null) { ReleaseIds = new(1, 3, 5) },
                VerifiedPredecessors = new[] { new ReleaseChecks.VerifiedPredecessor(file, "v1.0.0", row.Version, oldHash, 2, 4, true) }
            };
            Check(ReleaseChecks.MatchesOwnedStandalonePredecessor(row, release, prior, oldHash),
                "legacy standalone receipt without a tag can use the exact owned tag and verified catalog predecessor");
            Check(!ReleaseChecks.MatchesOwnedStandalonePredecessor(row, release, prior with { Repository = "fork/evidence" }, oldHash),
                "a fork cannot reuse standalone predecessor evidence");
            Check(!ReleaseChecks.MatchesOwnedStandalonePredecessor(row, release, prior with { PublishedTag = "1.0.0" }, oldHash),
                "a different exact installed tag is rejected");
            Check(!ReleaseChecks.MatchesOwnedStandalonePredecessor(row, release with { InspectedAssetAssembly = "OtherMod" }, prior, oldHash),
                "another assembly sharing the repository cannot use the predecessor");
            Check(!ReleaseChecks.MatchesOwnedStandalonePredecessor(row, release with { VerifiedPredecessors = null }, prior, oldHash),
                "legacy ownership without remote predecessor evidence cannot verify a publisher change");
            Check(!ReleaseChecks.MatchesOwnedStandalonePredecessor(row, release, prior, newHash),
                "modified installed bytes cannot match standalone ownership");
            File.Delete(receipt);
            Check(!ReleaseChecks.MatchesOwnedStandalonePredecessor(row, release, prior, oldHash),
                "an unowned mod cannot use legacy publisher continuity");
        }
        finally
        {
            File.Delete(receipt);
            File.Delete(path);
            Directory.Delete(mods);
            Directory.Delete(ownership);
            Directory.Delete(DllPackage.Root);
            if (!hadUserData) Directory.Delete(userData);
        }
    }

    private static void VerifyActivePluginReceipt(string folder, string template)
    {
        const string file = "ExamplePlugin.dll";
        string root = DllPackage.Root;
        string plugins = Path.Combine(folder, "Plugins");
        string inventory = Path.Combine(root, "PackageInventory");
        string store = Path.Combine(root, "PackageStore");
        string owner = Path.Combine(inventory, "plugin-" + file + ".json");
        bool hadUserData = Directory.Exists(Path.GetDirectoryName(root));
        Directory.CreateDirectory(plugins);
        Directory.CreateDirectory(inventory);
        Directory.CreateDirectory(store);
        string path = MakeFixture(plugins, template, Path.GetFileNameWithoutExtension(file), "ExamplePlugin",
            "Example", "1.0.0", "Publisher", plugin: true);
        byte[] original = File.ReadAllBytes(path);
        string digest = DllPackage.Digest(path);
        var row = new ModRow("Example", "1.0.0", file, ModState.Enabled, path)
            { RepositoryIdentity = new Inventory.RepositoryIdentity("ExamplePlugin", "Publisher"), ManagedPlugin = true };
        var source = new DllPackage.PackageSourceReceipt
        {
            Repository = "owner/plugin", Asset = file, Tag = "v1.0.0", Digest = digest, CatalogId = "fixture",
            RepositoryId = 1, ReleaseId = 2, AssetId = 3, Experimental = false
        };
        var member = new DllPackage.ManagedPackageMember(file, "EntryPoint", new FileInfo(path).Length, digest);
        var active = new DllPackage.ManagedPackageManifest(1, new string('C', 64), row.Version, new[] { member })
            { PublishedTag = source.Tag, Plugin = true, Source = source };
        string prefix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(file.ToUpperInvariant() + "\n" + digest)));
        string Store(DllPackage.ManagedPackageManifest manifest)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
            string record = Path.Combine(store, prefix + "-" + Convert.ToHexString(SHA256.HashData(bytes)) + ".json");
            File.WriteAllBytes(record, bytes);
            return record;
        }
        try
        {
            var legacy = active with { Source = null };
            string previous = Store(legacy);
            JsonElement Original(object operation) => JsonSerializer.SerializeToElement(operation).GetProperty("OriginalManifest");
            JsonElement Current() => Original(DllPackage.RemoveOperation(row));
            Check(!DllPackage.HasManagedPluginOwnership(row), "manual plugin cannot claim a historical installation");
            File.Copy(previous, owner);
            Check(!Current().TryGetProperty("Source", out _), "legacy receipt preserves its original lack of source");
            File.WriteAllBytes(owner, JsonSerializer.SerializeToUtf8Bytes(active));
            Reject(() => Current(), "same DLL and unrelated receipt cannot prove active ownership");
            string record = Store(active);
            Check(Current().GetRawText() == JsonSerializer.Serialize(active),
                "plugin operation keeps the exact active release and asset alongside legacy history");
            Check(DllPackage.HasManagedPluginOwnership(row), "inventory recognizes verified plugin ownership");
            Check(Original(DllPackage.CreateOperation(row, true, false, null, null)).GetRawText() == Current().GetRawText(),
                "plugin activation and removal use the same receipt");
            Check(Original(DllPackage.CreateOperation(row, true, true, path, digest)).GetRawText() == Current().GetRawText(),
                "plugin replacement preserves the original publisher evidence");
            File.AppendAllText(path, "tampered");
            Reject(() => Current(), "changed plugin digest rejected");
            File.WriteAllBytes(path, original);
            File.WriteAllText(owner, JsonSerializer.Serialize(active).Replace("owner/plugin", "other/plugin"));
            Reject(() => Current(), "changed plugin source rejected");
            File.WriteAllBytes(owner, JsonSerializer.SerializeToUtf8Bytes(active with { Plugin = false }));
            Reject(() => Current(), "standalone Mods receipt cannot claim a plugin");
            File.WriteAllBytes(owner, JsonSerializer.SerializeToUtf8Bytes(active with { Version = "2.0.0" }));
            Reject(() => Current(), "wrong plugin version rejected");
            File.Copy(record, owner, true);
            File.AppendAllText(record, " ");
            Reject(() => Current(), "corrupt plugin history rejected");
            Store(active);
            Store(active with { PackageId = new string('D', 64) });
            Reject(() => Current(), "ambiguous plugin ownership rejected");
        }
        finally
        {
            File.Delete(path);
            File.Delete(owner);
            foreach (string record in Directory.GetFiles(store, prefix + "-*.json")) File.Delete(record);
            foreach (string directory in new[] { plugins, inventory, store, root }) Directory.Delete(directory);
            if (!hadUserData) Directory.Delete(Path.GetDirectoryName(root));
        }
    }

    private static void VerifyStoredSourceWithLegacyReceipt(string folder)
    {
        const string file = "SourceFixture.dll", repository = "owner/fixture", tag = "v1.0.0-beta";
        const string id = "verified-track";
        string mods = Path.Combine(folder, "Mods");
        string root = DllPackage.Root;
        string store = Path.Combine(root, "PackageStore");
        string receipts = Path.Combine(root, "InstallSources");
        string path = Path.Combine(mods, file);
        string registry = Path.Combine(root, "Sources.json");
        bool hadUserData = Directory.Exists(Path.GetDirectoryName(root));
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(store);
        Directory.CreateDirectory(receipts);
        File.WriteAllText(path, "owned release payload");
        string digest = DllPackage.Digest(path);
        string selector = Path.Combine(receipts, digest + ".txt");
        var row = new ModRow("Source Fixture", "1.0.0", file, ModState.Enabled, path)
            { RepositoryIdentity = new Inventory.RepositoryIdentity("SourceFixture", "Verified Publisher") };
        var source = new DllPackage.PackageSourceReceipt
        {
            Repository = repository, Asset = file, Tag = tag, Digest = digest, CatalogId = id,
            RepositoryId = 1, ReleaseId = 2, AssetId = 3, Experimental = true
        };
        var member = new DllPackage.ManagedPackageMember(file, "EntryPoint", new FileInfo(path).Length, digest);
        var manifest = new DllPackage.ManagedPackageManifest(1, new string('C', 64), row.Version, new[] { member })
            { PublishedTag = tag, Source = source };
        byte[] record = JsonSerializer.SerializeToUtf8Bytes(manifest);
        string prefix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(file.ToUpperInvariant() + "\n" + digest)));
        string stored = Path.Combine(store, prefix + "-" + Convert.ToHexString(SHA256.HashData(record)) + ".json");
        var release = new ReleaseChecks.Entry(repository, file, row.Name, row.Version, null, null, true, false,
            "Verified Publisher", Array.Empty<string>(), true, null, tag)
        {
            UnifiedId = id, GitHubDigest = digest, PackageMembership = "singleReleaseAsset",
            UnifiedReleaseAsset = new(row.Version, digest, new Uri($"https://github.com/{repository}/releases/download/{tag}/{file}"),
                member.Size, null, Prerelease: true) { ReleaseIds = new(1, 2, 3) }
        };
        var stable = release with
        {
            Tag = "v1.1.0", Version = "1.1.0",
            UnifiedReleaseAsset = release.UnifiedReleaseAsset with
                { Version = "1.1.0", Prerelease = false, ReleaseIds = new(1, 4, 5) }
        };
        var entries = new List<ReleaseChecks.Entry> { release };
        try
        {
            File.WriteAllBytes(stored, record);
            Check(Resolve(entries).Exact.Experimental, "owned experimental source resolves without InstallSources");
            File.WriteAllLines(selector, new[] { repository, file, "", "False" });
            Check(Resolve(entries).Exact.Tag == tag, "a tagless legacy selector cannot mask the verified publication");
            File.WriteAllLines(selector, new[] { repository, "Renamed.dll", "old/", "False", "", "old/v0.8.0" });
            Check(Resolve(entries).Exact.Tag == tag, "a stale legacy asset and tag cannot override verified source identity");
            File.WriteAllLines(selector, new[] { repository, file, "", "False", "", tag });
            Check(Resolve(entries).Exact.Tag == tag, "the current selector and verified source agree");
            var reviewedRelease = Resolve(entries).Exact with { PackageMembership = "previousManagerAudit" };
            Check(!ReleaseChecks.HasUnifiedPackagePlan(reviewedRelease) &&
                ReleaseChecks.HasVerifiedReinstallPackage(reviewedRelease, source),
                "exact reinstall can use verified ownership of the already reviewed package");
            Check(!ReleaseChecks.HasVerifiedReinstallPackage(reviewedRelease, null) &&
                !ReleaseChecks.HasVerifiedReinstallPackage(reviewedRelease with { Blocked = true }, source) &&
                !ReleaseChecks.HasVerifiedReinstallPackage(reviewedRelease with { PackagePlanError = "incomplete" }, source),
                "exact reinstall requires stored evidence and preserves release blockers");
            Check(Resolve(new() { release, stable }).Match.Tag == stable.Tag, "a newer stable release is still discoverable");
            Check(Resolve(new() { release, release with { UnifiedId = "other-track" } }).Exact.UnifiedId == id,
                "a different mod in the same repository cannot reuse the verified source");
            foreach (var mismatch in new[]
            {
                release with { UnifiedId = "other-track" },
                release with { File = "Other.dll" },
                release with { UnifiedReleaseAsset = release.UnifiedReleaseAsset with { ReleaseIds = new(2, 2, 3) } },
                release with { UnifiedReleaseAsset = release.UnifiedReleaseAsset with { ReleaseIds = new(1, 4, 3) } },
                release with { UnifiedReleaseAsset = release.UnifiedReleaseAsset with { ReleaseIds = new(1, 2, 4) } },
                release with { UnifiedReleaseAsset = release.UnifiedReleaseAsset with { Digest = new string('D', 64) } },
                release with { UnifiedReleaseAsset = release.UnifiedReleaseAsset with { Digest = null } },
                release with { UnifiedReleaseAsset = release.UnifiedReleaseAsset with { Prerelease = false } }
            })
                Check(Resolve(new() { mismatch }).Exact.UnifiedId == null, "exact source rejects conflicting catalog evidence");
            File.WriteAllLines(selector, new[] { repository, file, "", "False" });
            File.AppendAllText(stored, " ");
            Check(Resolve(entries).Exact.UnifiedId == null, "a modified PackageStore record supplies no exact source");
            File.WriteAllBytes(stored, record);
            File.AppendAllText(path, "changed");
            Check(Resolve(entries).Exact.UnifiedId == null, "modified owned bytes supply no exact source");
            File.WriteAllText(path, "owned release payload");
            ReleaseChecks.Disconnect(row, ReleaseChecks.Options(row));
            Check(ReleaseChecks.IsDisconnected(row) && Resolve(new() { release, stable }).Match.UnifiedId == null &&
                Resolve(entries).Exact.UnifiedId == null, "explicit Disconnect survives a verified installed package");
        }
        finally
        {
            foreach (string fixtureFile in new[] { registry, selector, stored, path }) File.Delete(fixtureFile);
            foreach (string directory in new[] { mods, receipts, store, root }) Directory.Delete(directory);
            if (!hadUserData) Directory.Delete(Path.GetDirectoryName(root));
            ReleaseChecks.RefreshRegistry();
        }

        (ReleaseChecks.Entry Match, ReleaseChecks.Entry Exact) Resolve(List<ReleaseChecks.Entry> catalog)
        {
            var match = ReleaseChecks.MatchUnifiedUpdate(row, ReleaseChecks.Options(row), catalog, out var exact, out _);
            return (match, exact);
        }
    }

    private static void VerifyCatalogDetectionWithoutPublishedHash(string folder)
    {
        const string file = "DetectionFixture.dll", repository = "owner/detection", tag = "v1.0.0";
        string mods = Path.Combine(folder, "Mods");
        string root = DllPackage.Root;
        string ownership = Path.Combine(root, "PackageInventory");
        string receipts = Path.Combine(root, "InstallSources");
        string path = Path.Combine(mods, file);
        string manifestPath = Path.Combine(ownership, "single-" + file + ".json");
        string registry = Path.Combine(root, "Sources.json");
        string userData = Path.GetDirectoryName(root);
        bool hadUserData = Directory.Exists(userData);
        Directory.CreateDirectory(mods);
        Directory.CreateDirectory(ownership);
        Directory.CreateDirectory(receipts);
        File.WriteAllText(path, "owned package with an observed digest");
        string digest = DllPackage.Digest(path);
        string selector = Path.Combine(receipts, digest + ".txt");
        var row = new ModRow("Detection Fixture", "1.0.0", file, ModState.Enabled, path)
        {
            RepositoryIdentity = new Inventory.RepositoryIdentity("DetectionFixture", "Test Publisher"),
            FileStamp = DllPackage.ReadFileStamp(path)
        };
        var member = new DllPackage.ManagedPackageMember(file, "EntryPoint", new FileInfo(path).Length, digest);
        var manifest = new DllPackage.ManagedPackageManifest(1, new string('E', 64), row.Version, new[] { member })
            { PublishedTag = tag };
        var release = new ReleaseChecks.Entry(repository, file, row.Name, row.Version, null, null, true, false,
            "Test Publisher", Array.Empty<string>(), true, null, tag)
        {
            UnifiedId = "detection-fixture", InspectedAssetAssembly = "DetectionFixture", InspectedAssetHash = digest,
            PackageMembership = "singleReleaseAsset",
            UnifiedReleaseAsset = new(row.Version, null, new Uri($"https://github.com/{repository}/releases/download/{tag}/{file}"),
                member.Size, null, MissingPublishedChecksum: true) { ReleaseIds = new(10, 20, 30) }
        };
        var newer = release with
        {
            Version = "1.1.0", Tag = "v1.1.0", InspectedAssetHash = new string('F', 64),
            UnifiedReleaseAsset = release.UnifiedReleaseAsset with
            {
                Version = "1.1.0", Url = new Uri($"https://github.com/{repository}/releases/download/v1.1.0/{file}"),
                ReleaseIds = new(10, 21, 31)
            }
        };
        try
        {
            Check(!Resolve(release).CatalogIdentity.HasValue, "matching name and publisher alone cannot identify a release without a checksum");
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest));
            File.WriteAllLines(selector, new[] { repository, file, "v", "False" });
            var current = Resolve(release);
            Check(current.CatalogVersion == row.Version && current.CatalogIdentity.HasValue &&
                current.Error == ReleaseChecks.DiscoveryChecksumUnavailable && !current.GitHubConfirmsCurrent &&
                current.Assets.Count == 0 && !current.UnifiedPackage.HasValue,
                "exact owned source reports the current version without granting a verified package plan");
            var update = Resolve(newer);
            Check(update.CatalogVersion == newer.Version && update.CatalogIdentity.HasValue &&
                update.Error == ReleaseChecks.DiscoveryChecksumUnavailable && update.Assets.Count == 0 &&
                !update.UnifiedPackage.HasValue,
                "a newer version without a published checksum is visible and stays outside the automatic plan");
            Check(!Resolve(newer with { Repository = "fork/detection" }).CatalogIdentity.HasValue &&
                !Resolve(newer with { InspectedAssetAssembly = "AnotherAssembly" }).CatalogIdentity.HasValue,
                "forks and different assemblies cannot borrow the owned source identity");
            Check(!Resolve(newer, newer with { UnifiedId = "different-track", Name = "Sibling Mod" }).CatalogIdentity.HasValue,
                "two catalog identities using the same bound asset cannot yield an update claim");
            Check(!Resolve(release with { InspectedAssetHash = new string('A', 64) }).CatalogIdentity.HasValue,
                "conflicting bytes for the same release cannot yield a current claim");
            ReleaseChecks.Disconnect(row, ReleaseChecks.Options(row));
            Check(Resolve(newer).Error == ReleaseChecks.SourceDisconnected && !Resolve(newer).CatalogIdentity.HasValue,
                "an explicit disconnect takes precedence over owned source evidence");
            var remembered = ReleaseChecks.RememberedOptions(row);
            Check(remembered.Repository == repository && remembered.Asset == file && remembered.TagPrefix == "v",
                "the repository editor can reuse the prior asset and discovery prefix after disconnect");
            Check(ReleaseChecks.MatchCatalogOnlyConnection(row, remembered, null, new() { release }, out _).UnifiedId == release.UnifiedId &&
                ReleaseChecks.IsDisconnected(row), "asset discovery can show an owned catalog match without reconnecting it");
            Check(ReleaseChecks.MatchCatalogOnlyConnection(row, remembered, tag, new() { release }, out _).UnifiedId == release.UnifiedId &&
                ReleaseChecks.MatchCatalogOnlyConnection(row, remembered, "v9.9.9", new() { release }, out _).UnifiedId == null &&
                ReleaseChecks.MatchCatalogOnlyConnection(row, remembered, "latest", new() { release }, out _).UnifiedId == null,
                "a release URL only identifies the exact catalog tag, never a different tag or a moving alias");
            Check(ReleaseChecks.MatchCatalogOnlyConnection(row, remembered with { Asset = "Another.dll" }, null,
                    new() { release }, out _).UnifiedId == null &&
                ReleaseChecks.MatchCatalogOnlyConnection(row, remembered with { Repository = "fork/detection" }, null,
                    new() { release with { Repository = "fork/detection" } }, out _).UnifiedId == null &&
                ReleaseChecks.MatchCatalogOnlyConnection(row, remembered, null,
                    new() { release, release with { UnifiedId = "different-track", Name = "Sibling Mod" } }, out _).UnifiedId == null,
                "asset discovery cannot reconnect through a different asset, a fork, or ambiguous catalog ownership");
            var connected = ReleaseChecks.Connect(row, "https://github.com/" + repository, file, "v", false,
                new() { release }, null, CancellationToken.None).GetAwaiter().GetResult();
            Check(connected.CatalogIdentity.HasValue && connected.Assets.Count == 0 && !ReleaseChecks.IsDisconnected(row) &&
                ReleaseChecks.Options(row).CatalogOnly && !File.ReadAllText(registry).Contains("|loaded|", StringComparison.Ordinal),
                "explicit reconnection persists catalog identity without recording verified publisher bytes");
            var verifiedNewer = newer with
            {
                GitHubDigest = newer.InspectedAssetHash,
                UnifiedReleaseAsset = newer.UnifiedReleaseAsset with { Digest = newer.InspectedAssetHash, MissingPublishedChecksum = false }
            };
            Check(ReleaseChecks.MatchCatalogOnlyConnection(row, remembered, null, new() { verifiedNewer }, out _).UnifiedId == null,
                "a release with a published checksum keeps the existing package verification path");
            Check(Resolve(verifiedNewer).Error == ReleaseChecks.DiscoverySourceUnverified &&
                Resolve(verifiedNewer).Assets.Count == 0,
                "a newly published checksum cannot silently promote an identity-only connection into an automatic update");

            File.WriteAllText(path, "the verified update payload");
            string updatedHash = DllPackage.Digest(path);
            row = new ModRow(row.Name, "1.1.0", file, ModState.Enabled, path)
                { RepositoryIdentity = row.RepositoryIdentity, FileStamp = DllPackage.ReadFileStamp(path) };
            var accepted = verifiedNewer with
            {
                GitHubDigest = updatedHash, InspectedAssetHash = updatedHash,
                UnifiedReleaseAsset = verifiedNewer.UnifiedReleaseAsset with { Digest = updatedHash }
            };
            Check(Resolve(accepted).Error == null && Resolve(accepted).GitHubConfirmsCurrent &&
                Resolve(accepted).CatalogVersion == row.Version,
                "after a verified update, the installed bytes and catalog release agree and are current");
        }
        finally
        {
            foreach (string fixtureFile in new[] { registry, selector, manifestPath, path }) File.Delete(fixtureFile);
            foreach (string directory in new[] { mods, receipts, ownership, root }) Directory.Delete(directory);
            if (!hadUserData) Directory.Delete(userData);
            ReleaseChecks.RefreshRegistry();
        }

        ReleaseChecks.Result Resolve(params ReleaseChecks.Entry[] entries) =>
            ReleaseChecks.ResolveUnified(row, new ReleaseChecks.CatalogReport(new(entries), new()), null);
    }

    private static void VerifyPublisherReleaseInitialization()
    {
        const string repository = "owner/mod";
        var source = System.Text.Json.Nodes.JsonNode.Parse(
            @"{""mods"":[{""name"":""Example"",""modURL"":""https://github.com/owner/mod"",
              ""version"":""1.2.0"",""downloadURL"":""https://github.com/owner/mod/releases/download/v1.2.0/Mod.dll"",
              ""status"":{""working"":true,""beta"":false},""testedon"":{""tldversion"":""2.60"",""mlversion"":""0.7.2""}}]}");
        var release = new DllPackage.DeveloperRelease(123, "v1.3.0", "Mod.dll", false);
        var row = DeveloperRepository.FindPriorStableEntry(source, "Example", repository, release, "1.3.0");
        Check(row != null, "a unique matching older stable publisher row can initialize its new release");
        Check(DeveloperRepository.FindPriorStableEntry(source, null, repository, release, "1.3.0") == null &&
            DeveloperRepository.FindPriorStableEntry(source, null, repository, release, "1.3.0", allowUniqueAsset: true) == row,
            "only an explicit collection source fallback can match exact repository and asset without a metadata name");
        Check(DeveloperRepository.FindPriorStableEntry(source, "Example", repository, release, "1.1.0") == null,
            "publisher initialization cannot overwrite a newer release");
        Check(DeveloperRepository.FindPriorStableEntry(source, "Example", "another/mod", release, "1.3.0") == null,
            "publisher initialization cannot claim another repository");
        Check(DeveloperRepository.FindPriorStableEntry(source, "Example", repository, release with { Asset = "Other.dll" }, "1.3.0") == null,
            "publisher initialization cannot claim a different asset");
        Check(DeveloperRepository.FindPriorStableEntry(source, "Example", repository, release with { Prerelease = true }, "1.3.0-alpha") == null,
            "an experimental release cannot overwrite a stable publisher row");
        DeveloperRepository.InitializeRelease(row, repository, release, "1.3.0");
        Check(row["version"]?.ToString() == "1.3.0" && row["downloadURL"]?.ToString().EndsWith("/v1.3.0/Mod.dll") == true &&
            row["status"]?["working"] == null && row["testedon"] == null && row["status"]?["beta"] != null,
            "an initialized publisher row contains the new source identity without old test results");

        using var catalog = JsonDocument.Parse(
            @"{""schemaVersion"":1,""mods"":[
                {""id"":""9b05bac3-d0d8-4108-9706-3acdcbd31e51"",""repository"":""gizlikodlar/example"",""name"":""Owned"",
                 ""asset"":""Example.dll"",""status"":""matched"",""origins"":[""collection""],
                 ""channels"":{""stable"":{""version"":""1.0.0"",""tag"":""v1.0.0"",""asset"":{""name"":""Example.dll"",
                   ""url"":""https://github.com/gizlikodlar/example/releases/download/v1.0.0/Example.dll"",""size"":1024}}}},
                {""id"":""9b05bac3-d0d8-4108-9706-3acdcbd31e52"",""repository"":""someone/example"",""name"":""External"",""origins"":[""collection""]},
                {""id"":""9b05bac3-d0d8-4108-9706-3acdcbd31e53"",""repository"":""gizlikodlar/another"",""name"":""Community"",""origins"":[""community""]}]}");
        var listings = new List<ReleaseChecks.UnifiedMod>();
        _ = ReleaseChecks.ReadUnifiedSnapshot(catalog.RootElement, listings);
        Check(listings[0].PublisherSourceFallback && listings[0].Source == DeveloperRepository.CollectionPublisherSource &&
            !listings[1].PublisherSourceFallback && !listings[2].PublisherSourceFallback,
            "the trusted publisher JSON fallback is limited to the publisher's own collection entries");
    }

    private static void VerifyRestartOutcomes()
    {
        Check(ManagerMod.TransactionOutcome(new[] { "FilesVerified" }, false) == "success", "normal quit reports verified files");
        Check(ManagerMod.TransactionOutcome(new[] { "FilesVerified" }, true) == "restart-file-verified",
            "verified files do not complete a requested restart");
        Check(ManagerMod.TransactionOutcome(new[] { "FilesVerified", "RestartDelegated", "GameProcessObserved" }, true) == "restart-started",
            "an observed process leaves the restart pending");
        Check(ManagerMod.TransactionOutcome(new[] { "FilesVerified", "GameProcessObserved", "RestartFailed" }, true) == "restart-failed-applied",
            "startup failure preserves the separate verified file result");
        Check(ManagerMod.TransactionOutcome(new[] { "FilesVerified", "GameProcessObserved", "MainMenuReady" }, true) == "restart-ready",
            "restart completes after the process and ready menu are observed");
        Check(ManagerMod.TransactionOutcome(new[] { "PreflightFailed", "GameProcessObserved", "MainMenuReady" }, true) == "restart-ready-deferred",
            "a restart with a retained plan does not report applied files");
        Check(ManagerMod.TransactionOutcome(new[] { "PreflightFailed", "RestartFailed" }, true) == "restart-failed",
            "a failed restart with a retained plan does not report applied files");
    }

    private static void VerifyRestartLifecycle(string folder)
    {
        foreach (bool existing in new[] { false, true })
        {
            string path = Path.Combine(folder, "restart-" + existing + ".json");
            var store = new NotificationStore(path);
            if (existing)
            {
                store.Set("recovery", "Retained", "Review the plan", NotificationLevel.Error, action: "recovery");
                store.Set("outcome:transaction:previous", "Previous", "Done", NotificationLevel.Success);
                store.Set("outcome:transaction:previous", null, null, default);
                store.Save();
                store = new NotificationStore(path);
                Check(store.PendingToastCount == 1, "legacy outcome is silent and active recovery remains");
            }
            store.Set("pending", "Restart required", "20 changes", NotificationLevel.Information, action: "pending");
            var original = store.Items[0];
            string id = Guid.NewGuid().ToString("N"), key = "transaction:" + id;
            store.BeginTransaction(id, true);
            Check(original.Key == key && original.Read && !original.ToastPending && original.Action == null,
                "pending notice handed off to the scheduled transaction");
            store.Save();
            store = new NotificationStore(path);
            store.MarkAllRead();
            foreach (string step in new[] { "Files verified", "Game process started" })
                store.UpdateTransaction(key, step, "Waiting", NotificationLevel.Information, false);
            Check(store.PendingToastCount == 0 && store.Items.FindAll(n => n.Key == key).Count == 1,
                "intermediate states reuse a single silent notice");
            store.UpdateTransaction(key, "Game restart complete", "Ready", NotificationLevel.Success, true);
            store.UpdateTransaction(key, "Late scan", "Waiting", NotificationLevel.Warning, false);
            var outcome = store.Items[0];
            Check(outcome.Key == key && outcome.Resolved && !outcome.Read && outcome.Level == NotificationLevel.Success &&
                store.PendingToastCount == 1, "one terminal toast, stale scan ignored");
            store.Save();
            store = new NotificationStore(path);
            Check(store.Items[0].Key == key && store.PendingToastCount == 0 && !store.Items[0].Read,
                "outcome history persists without repeated popup");
            store.BeginTransaction(Guid.NewGuid().ToString("N"), true);
            store.UpdateTransaction(store.Items[0].Key, "Game restart failed", "Exit", NotificationLevel.Warning, true);
            store.MarkRead(store.Items[0]);
            Check(store.PendingToastCount == 0 && store.Items[0].Read, "reading a failure acknowledges its popup");
            store.ClearAll();
            Check(store.VisibleItems.Count == (existing ? 1 : 0) && store.VisibleItems.TrueForAll(n =>
                n.Action == "recovery" && !n.Resolved && n.Read && !n.Dismissed), "clear preserves recovery");
        }
        Check(ManagerMod.TransactionOutcome(new[] { "FilesVerified", "RestartUnconfirmed" }, true) ==
            "restart-unconfirmed-applied", "missing process evidence does not mean verified files failed");
        Check(ManagerMod.TransactionOutcome(new[] { "PreflightFailed", "RestartUnconfirmed" }, true) ==
            "restart-unconfirmed", "inconclusive restart does not imply file success");
        Check(ManagerMod.TransactionOutcome(new[] { "FilesVerified", "MainMenuReady" }, true) ==
            "restart-file-verified", "unpaired ready signal cannot confirm restart");
        string ready = Path.Combine(folder, "MainMenuReady.txt");
        File.WriteAllText(ready, "old");
        System.Threading.Tasks.Task attempt;
        using (File.Open(ready, FileMode.Open, FileAccess.Read, FileShare.None))
            attempt = ManagerMod.WriteMenuReady(folder, "123|456");
        attempt.GetAwaiter().GetResult();
        Check(File.ReadAllText(ready) == "123|456" && Directory.GetFiles(folder, "*.ready.tmp").Length == 0,
            "transient menu acknowledgement lock retried atomically");
        foreach (int width in new[] { 2560, 3440, 3840, 5120 })
            Check(ManagerMod.InterfaceScale(width, 1440) == ManagerMod.InterfaceScale(2560, 1440),
                "constant 1440p UI scale at width " + width);
    }

    private static void VerifyComponentCatalogs(string folder)
    {
        const string hash = "0123456789abcdef0123456789abcdef";
        const string valid = "{\"m_LocatorId\":\"Example\",\"m_InternalIds\":[\"assets/demo.bundle\"]}";
        void Inspect(string file = "bundle/catalog_example.hash", string value = hash, string json = valid)
        {
            string path = Path.Combine(folder, "catalog.modcomponent");
            using (var stream = File.Create(path))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                foreach (var member in new[] { (file, value), ("bundle/catalog_example.json", json), ("bundle/demo.bundle", "data") })
                {
                    using var writer = new StreamWriter(zip.CreateEntry(member.Item1).Open());
                    writer.Write(member.Item2);
                }
            DllPackage.VerifyExistingComponent(path, CancellationToken.None).GetAwaiter().GetResult();
        }
        Inspect();
        Check(true, "paired catalog hash and local bundle accepted");
        Reject(() => Inspect("catalog_example.hash"), "top-level component hash rejected");
        Reject(() => Inspect("bundle/catalog_other.hash"), "orphan hash rejected");
        Reject(() => Inspect("bundle/../catalog_example.hash"), "catalog traversal rejected");
        Reject(() => Inspect(value: hash + hash), "oversized catalog hash rejected");
        Reject(() => Inspect(value: new string('z', 32)), "non-hex catalog hash rejected");
        Reject(() => Inspect(json: "{}"), "non-catalog JSON rejected");
        Reject(() => Inspect(json: valid.Replace("demo.bundle", "other.bundle")), "missing local bundle rejected");
        Reject(() => Inspect(json: valid.Replace("assets/", "https://host/")), "remote bundle rejected");
    }

    private static void VerifyRetainedPlanSelection(string folder)
    {
        string first = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".json");
        string second = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(first, "{}");
        File.WriteAllText(second, "{}");
        string selected = ManagerMod.FindRetainedPlan(folder);
        Check(selected == first || selected == second, "recovery selects a retained plan without applying it");
        string remaining = selected == first ? second : first;
        string archived = Path.ChangeExtension(selected, ".cancelled.json");
        File.Move(selected, archived);
        Check(ManagerMod.FindRetainedPlan(folder) == remaining && File.ReadAllText(remaining) == "{}",
            "recovery finds the remaining plan after the first is archived");
        File.Delete(remaining);
        File.Delete(archived);
    }

    private static void VerifyDependencyCatalogComparison(string snapshotPath)
    {
        string json = File.ReadAllText(snapshotPath);
        using var original = JsonDocument.Parse(json);
        using var refreshed = JsonDocument.Parse(json);
        var before = ReleaseChecks.ReadUnifiedEntries(original.RootElement);
        var after = ReleaseChecks.ReadUnifiedEntries(refreshed.RootElement);
        Check(!ReferenceEquals(before, after) && ReleaseChecks.SameDependencyCatalog(before, after),
            "independent parses of the actual catalog have equivalent dependency evidence");
        int index = after.FindIndex(entry => entry.UnifiedId != null && entry.InspectedAssetAssembly != null);
        Check(index >= 0, "actual catalog contains an inspected package");
        var entry = after[index];
        after[index] = entry with { Description = "Presentation changed", Updated = DateTime.UtcNow };
        Check(ReleaseChecks.SameDependencyCatalog(before, after), "presentation changes alone do not invalidate dependencies");
        Changed(entry with { Dependencies = new[] { "DifferentRequiredDependency" } }, "required dependency");
        Changed(entry with { OptionalDependencies = new[] { "DifferentOptionalDependency" } }, "optional dependency");
        Changed(entry with { Version = "999.0.0" }, "release version");
        Changed(entry with { UnifiedId = "different-id" }, "canonical provider identity");
        Changed(entry with { Repository = "example/different" }, "repository identity");
        Changed(entry with { Tag = "different-tag" }, "release tag");
        Changed(entry with { VerifiedContentMembers = new[] { "Different.modcomponent" } }, "content provider");
        Changed(entry with { CatalogAliases = new[] { "Different alias" } }, "provider alias");
        Changed(entry with { Plugin = !entry.Plugin }, "provider target");
        Changed(entry with { Blocked = !entry.Blocked }, "provider eligibility");
        Changed(entry with { UnifiedReleaseAsset = entry.UnifiedReleaseAsset with { Digest = new string('A', 64) } },
            "published digest");
        Changed(entry with { RequiredAssemblyVersions = new() { ["DifferentAssembly"] = new Version(99, 0) } },
            "minimum assembly version");
        Changed(entry with { LoaderRequirements = new[] { LoaderVersionRequirement.Parse("99.0.0", true) } },
            "loader requirement");
        after[index] = entry;
        after.RemoveAt(index);
        Check(!ReleaseChecks.SameDependencyCatalog(before, after), "removed provider invalidates dependencies");

        void Changed(ReleaseChecks.Entry replacement, string field)
        {
            after[index] = replacement;
            Check(!ReleaseChecks.SameDependencyCatalog(before, after), field + " invalidates dependencies");
        }
    }

    private static void VerifyStartupDependencySelection(string folder)
    {
        const string name = "AuditProvider";
        ModRow Provider(string file, string version, ModState state) => new(name, version, file, state, Path.Combine(folder, file))
        {
            Dependencies = new(name, Version.Parse(version), new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase))
        };
        var consumer = new ModRow("AuditConsumer", "1.0.0", "AuditConsumer.dll", ModState.Enabled, Path.Combine(folder, "AuditConsumer.dll"))
        {
            Dependencies = new("AuditConsumer", new Version("1.0.0.0"),
                new(StringComparer.OrdinalIgnoreCase) { [name] = new Version("2.0.0.0") }, new(StringComparer.OrdinalIgnoreCase))
        };
        var enabled = Provider("AuditProvider.dll", "1.0.0.0", ModState.Enabled);
        var disabled = Provider("AuditProviderDisabled.dll", "2.0.0.0", ModState.Disabled);
        var rows = new List<ModRow> { consumer, enabled, disabled };
        var notices = DllPackage.InspectActiveDependencies(rows, new(), CancellationToken.None);
        Check(notices.Exists(issue => issue.State == DllPackage.DependencyVersionMismatch && issue.InstalledVersion == "1.0.0.0"),
            "a disabled copy cannot satisfy or hide an active provider's version mismatch");
        var graph = DllPackage.ReadDependencies(rows, new());
        Check(graph.DependentsInRemovalOrder(enabled).Contains(consumer) && !graph.DependentsInRemovalOrder(disabled).Contains(consumer),
            "uninstall and startup resolve the same active copy");

        var store = new NotificationStore(Path.Combine(folder, "dependency-notifications.json"));
        ManagerMod.ReconcileDependencyNotices(store, notices);
        var warning = store.Items.Find(item => item.Key.StartsWith("dependency:", StringComparison.Ordinal));
        Check(warning != null && !warning.Resolved && !NotificationStore.CanDismiss(warning),
            "a real installed dependency mismatch remains actionable");
        store.Save();
        store = new NotificationStore(Path.Combine(folder, "dependency-notifications.json"));
        ManagerMod.ReconcileDependencyNotices(store, notices);
        store.ClearAll();
        Check(store.Items.Exists(item => item.Key == warning.Key && !item.Resolved),
            "a persisted dependency mismatch survives startup reconciliation and Clear All");
        rows[1] = Provider("AuditProvider.dll", "2.0.0.0", ModState.Enabled);
        ManagerMod.ReconcileDependencyNotices(store, DllPackage.InspectActiveDependencies(rows, new(), CancellationToken.None));
        Check(store.Items.Exists(item => item.Key == warning.Key && item.Resolved && !item.ToastPending),
            "a compatible provider upgrade moves the real warning to history");
        rows[1] = enabled;
        ManagerMod.ReconcileDependencyNotices(store, DllPackage.InspectActiveDependencies(rows, new(), CancellationToken.None));
        Check(store.Items.Exists(item => item.Key == warning.Key && !item.Resolved && item.ToastPending),
            "a later genuine mismatch creates a fresh alert");
        rows.Remove(consumer);
        ManagerMod.ReconcileDependencyNotices(store, DllPackage.InspectActiveDependencies(rows, new(), CancellationToken.None));
        Check(store.Items.Exists(item => item.Key == warning.Key && item.Resolved && !item.ToastPending),
            "removing the dependent resolves the last active mismatch");
        store.ClearAll();
        store.Save();
        store = new NotificationStore(Path.Combine(folder, "dependency-notifications.json"));
        ManagerMod.ReconcileDependencyNotices(store, DllPackage.InspectActiveDependencies(rows, new(), CancellationToken.None));
        Check(store.Items.Count == 0, "a cleared dependency warning does not return on restart after consumer removal");

        rows.Clear();
        rows.Add(consumer);
        var missing = DllPackage.InspectActiveDependencies(rows, new(), CancellationToken.None);
        var summary = new DllPackage.PackageVerificationSummary(0, 0, 0, false);
        var report = PackageVerificationReport.Create(summary, rows, null, missing);
        ManagerMod.ReconcilePackageVerificationNotification(store, report, true);
        Check(report.MissingDependencies == 1 && store.Items.Exists(item => item.Key == "package-verification" && !item.Resolved),
            "an actually missing installed dependency remains an active package verification warning");
        store.Save();
        store = new NotificationStore(Path.Combine(folder, "dependency-notifications.json"));
        var deferred = PackageVerificationReport.Create(summary with { Deferred = true }, rows, null, null);
        ManagerMod.ReconcilePackageVerificationNotification(store, deferred, true);
        store.ClearAll();
        Check(store.Items.Exists(item => item.Key == "package-verification" && !item.Resolved),
            "deferred verification and Clear All never erase a genuine missing dependency");
        rows.Add(Provider("AuditProvider.dll", "2.0.0.0", ModState.Enabled));
        report = PackageVerificationReport.Create(summary, rows, null, DllPackage.InspectActiveDependencies(rows, new(), CancellationToken.None));
        ManagerMod.ReconcilePackageVerificationNotification(store, report, false);
        Check(report.MissingDependencies == 0 && !store.Items.Exists(item => item.Key == "package-verification"),
            "successful dependency installation clears the aggregate warning using the real graph");
        store.Save();
    }

    private static void VerifyAlternativeFolderNames()
    {
        foreach (string folder in new[] { "Localized v1.2", "几何学放置v1.2", "Édition française 1.2" })
            Check(DllPackage.SafeAlternativeFolder(folder), "a localized alternative wrapper may include an internal dot");
        foreach (string folder in new[] { ".", "..", "../目录", "目录/..", @"目录\..", "C:目录", "目录.", " 目录", "CON.目录" })
            Check(!DllPackage.SafeAlternativeFolder(folder), "an alternative wrapper cannot escape or alias a Windows path");
    }

    private static void VerifyTargetGameEvidence()
    {
        const string file = "Fixture.dll", tag = "v1.0.0";
        string digest = new('C', 64);
        var url = new Uri($"https://github.com/example/fixture/releases/download/{tag}/{file}");
        ReleaseChecks.Entry Parse(long repositoryId, long releaseId, long assetId, bool reviewed, string hashSource)
        {
            var asset = new
            {
                id = assetId, name = file, url = url.AbsoluteUri, size = 100, expectedSha256 = digest,
                hashSource, hashes = new Dictionary<string, string> { [hashSource] = digest },
                communityCatalogHash = reviewed
            };
            var release = new { releaseId, tag, version = "1.0.0", packageMembership = "singleReleaseAsset",
                asset, packageMetadata = new { assetSha256 = digest } };
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                mods = new[] { new { id = "11865543-70db-4d90-83d7-aac61bcdb7af", repository = "example/fixture",
                    repositoryId, name = "Fixture", status = "matched", channels = new { stable = release } } }
            }));
            return ReleaseChecks.ReadUnifiedEntries(document.RootElement)[0];
        }

        var exact = Parse(1, 2, 3, true, "catalogSha256");
        bool Accepts(ReleaseChecks.Entry entry) => ManagerMod.CatalogTargetEvidence(entry, file, entry.UnifiedReleaseAsset).HasValue;
        Check(Accepts(exact), "a reviewed catalog checksum binds the exact repository, release and asset");
        Check(Accepts(Parse(1, 2, 3, false, "publisherSha256")), "an exact publisher checksum binds the target evidence");
        Check(!Accepts(Parse(1, 2, 3, false, "catalogSha256")), "a byte scan without reviewed provenance cannot establish the target");
        Check(!Accepts(Parse(0, 2, 3, true, "catalogSha256")) && !Accepts(Parse(1, 0, 3, true, "catalogSha256")) &&
            !Accepts(Parse(1, 2, 0, true, "catalogSha256")), "reviewed checksum evidence needs all exact release IDs");
        Check(!Accepts(exact with { Tag = "V1.0.0" }) &&
            !Accepts(exact with { Tag = "latest" }), "another tag or mutable alias cannot supply reviewed target evidence");
        Check(!ManagerMod.CatalogTargetEvidence(exact, file, exact.UnifiedReleaseAsset with { Digest = new string('D', 64) }).HasValue &&
            !Accepts(exact with { Repository = "other/fixture" }) &&
            !ManagerMod.CatalogTargetEvidence(exact, file,
                exact.UnifiedReleaseAsset with { ReleaseIds = new DllPackage.CatalogReleaseIds(1, 2, 4) }).HasValue,
            "target evidence cannot be reused with different bytes, repository or asset ID");
        Check(ManagerMod.StandaloneBackupEvidence(new() { exact }, "Fixture", file, "1.0.0", digest, 100) == exact,
            "standalone restore carries exact published target evidence");
        Check(ManagerMod.StandaloneBackupEvidence(new() { exact with { Blocked = true } }, "Fixture", file, "1.0.0", digest, 100) == null &&
            ManagerMod.StandaloneBackupEvidence(new() { exact }, "Fixture", file, "1.0.0", new string('D', 64), 100) == null &&
            ManagerMod.StandaloneBackupEvidence(new() { exact }, "Fixture", file, "1.0.0", digest, 101) == null &&
            ManagerMod.StandaloneBackupEvidence(new() { exact, exact with { UnifiedId = "other-source" } }, "Fixture", file, "1.0.0", digest, 100) == null,
            "standalone restore rejects blocked, changed and ambiguous target evidence");
    }

    private static void VerifyPackagePlanEvidence()
    {
        const string repository = "example/package";
        string digest = new('a', 64);
        object Asset(long id, string file, string tag, string repo, string hash) => new
        {
            id, name = file, url = $"https://github.com/{repo}/releases/download/{tag}/{file}", size = 100,
            sha256 = hash
        };
        ReleaseChecks.Entry Read(string file, string tag, string membership, params object[] siblings)
        {
            var release = new
            {
                releaseId = 10, tag, version = "1.0.0", packageMembership = membership,
                asset = Asset(11, file, tag, repository, digest), otherAssets = siblings
            };
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                mods = new[] { new { id = "45f8e513-8994-4ec1-a85f-37d039f7bf26", repository, name = "Fixture",
                    status = "matched", channels = new { stable = release } } }
            }));
            return ReleaseChecks.ReadUnifiedEntries(document.RootElement)[0];
        }

        const string previewFile = "Language.rar", tag = "v1.0.0", fileName = "Fixture.dll";
        var alternate = Asset(12, previewFile, tag, repository, new string('b', 64));
        var plan = Read(fileName, tag, "requiresReview", alternate);
        Check(plan.ArchiveAlternative.HasValue && !ReleaseChecks.HasUnifiedPackagePlan(plan),
            "an exact archive can be reviewed without promoting unresolved release membership");
        var row = new ModRow(plan.Name, plan.Version, plan.File, ModState.Enabled, null);
        var layout = new DllPackage.ArchiveLayout { Folder = "", Main = plan.File, Version = plan.Version, PublishedTag = plan.Tag };
        var member = new DllPackage.ManagedPackageMember(plan.File, "EntryPoint", 100, plan.UnifiedReleaseAsset.Digest);
        var ownership = new DllPackage.InstalledPackage("receipt", digest, digest, layout, false, new[] { member });
        Check(ReleaseChecks.MatchesManualPackage(plan, row, plan.Repository), "an unowned DLL still follows the manual package check");
        row.PackageIntegrity = new(ownership, DllPackage.PackageIntegrityState.Verified, Array.Empty<DllPackage.DamagedPackageMember>());
        Check(!ReleaseChecks.MatchesManualPackage(plan, row, plan.Repository) &&
            ReleaseChecks.MatchesManualPackage(plan with { Tag = "v2.0.0" }, row, plan.Repository),
            "only exact verified ownership clears the manual label after restart");
        Check(ManagerMod.SelectBrowseRelease(plan with { UnifiedId = null, ArchiveAlternative = null }, new() { plan })
            .ArchiveAlternative == plan.ArchiveAlternative, "Browse Mods preserves the exact alternative evidence");
        Check(!Read(fileName, tag, "requiresReview", alternate, Asset(13, "GameData.zip", tag, repository, digest)).ArchiveAlternative.HasValue,
            "multiple unclassified assets need publisher evidence");
        Check(!Read(fileName, tag, "requiresReview", Asset(12, previewFile, tag, "example/other", digest)).ArchiveAlternative.HasValue,
            "an alternative from a different repository is rejected");
        Check(!Read(fileName, tag, "requiresReview", Asset(12, previewFile, "v2.0.0", repository, digest)).ArchiveAlternative.HasValue,
            "an alternative from a different tag is rejected");
        Check(!Read(fileName, tag, "requiresReview", Asset(11, previewFile, tag, repository, digest)).ArchiveAlternative.HasValue &&
            !Read(fileName, tag, "requiresReview", Asset(12, previewFile, tag, repository, null)).ArchiveAlternative.HasValue,
            "an alternative needs a distinct asset ID and published SHA-256");
        Check(ReleaseChecks.HasUnifiedPackagePlan(Read("Fixture.modcomponent", "ContentRelease", "singleModComponent")) &&
            !ReleaseChecks.HasUnifiedPackagePlan(Read("Fixture.modcomponent", "ContentRelease", "singleModComponent", alternate)) &&
            !ReleaseChecks.HasUnifiedPackagePlan(Read(fileName, tag, "singleModComponent")),
            "verified content plans retain their exact non-numeric tag, asset type and membership");
    }

    private static void VerifyContentArchives(string folder)
    {
        string raw = Path.Combine(folder, "Fixture.modcomponent"), direct = Path.Combine(folder, "content.zip"),
            wrapped = Path.Combine(folder, "wrapped.zip");
        using (var stream = File.Open(raw, FileMode.CreateNew))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        using (var build = new StreamWriter(zip.CreateEntry("BuildInfo.json").Open()))
            build.Write("{\"Name\":\"FixtureContent\",\"Author\":\"TestAuthor\",\"Version\":\"1.0.0\"}");
        File.Copy(raw, direct);
        var source = new DllPackage.ContentMetadata("Fixture Content Display Name", "TestAuthor", "example/package", Array.Empty<string>())
            { DeclaredName = "FixtureContent", ArchiveAsset = "content.zip" };

        DllPackage.ArchiveLayout Stage(string path, DllPackage.ContentMetadata metadata, string expected = null) =>
            DllPackage.TryStageContentArchive(path, false, DllPackage.Digest(path), "1.0.0", metadata, expected, CancellationToken.None)
                .GetAwaiter().GetResult();

        var directPlan = Stage(direct, source);
        Check(directPlan.Main == "content.modcomponent" && directPlan.Files[0].Staged == direct &&
            directPlan.Content.Name == source.Name && directPlan.Content.Dependencies.Length == 1,
            "a pinned DLL-free ZIP retains its payload, display name and content loader requirement");
        Reject(() => Stage(direct, null), "an unverified content archive remains manual");
        Reject(() => Stage(direct, source, "unrelated.modcomponent"), "content reinstall cannot change its target");
        void AddContent(string member, ZipArchiveMode mode)
        {
            using var stream = File.Open(wrapped, FileMode.OpenOrCreate);
            using var zip = new ZipArchive(stream, mode);
            using var input = File.OpenRead(raw);
            using var output = zip.CreateEntry(member).Open();
            input.CopyTo(output);
        }
        AddContent("Contents/Fixture.modcomponent", ZipArchiveMode.Create);
        var wrappedPlan = Stage(wrapped, source);
        Check(wrappedPlan.Main == "Fixture.modcomponent" && wrappedPlan.Files[0].Hash == DllPackage.Digest(raw) &&
            wrappedPlan.Files[0].Staged != wrapped, "a pinned wrapper stages only its verified content member");
        AddContent("Contents/Another.modcomponent", ZipArchiveMode.Update);
        Reject(() => Stage(wrapped, source), "a wrapper with two unclassified content payloads stays manual");
    }

    private static void VerifyStandaloneOwnershipRecheck(string folder)
    {
        var directories = new DllPackage.PackageDirectories(folder, folder, folder);
        Directory.CreateDirectory(directories.Ownership);
        string file = Path.Combine(folder, "Reviewed.dll"), receipt = Path.Combine(directories.Ownership, "single-Reviewed.dll.json");
        try
        {
            File.WriteAllText(file, "first payload");
            long size = new FileInfo(file).Length;
            string digest = DllPackage.Digest(file);
            var member = new DllPackage.ManagedPackageMember("Reviewed.dll", "EntryPoint", size, digest);
            var manifest = new DllPackage.ManagedPackageManifest(1, digest, "1.0.0", new[] { member }) { PublishedTag = "v1.0.0" };
            File.WriteAllText(receipt, JsonSerializer.Serialize(manifest));
            var row = new ModRow("Reviewed", "1.0.0", "Reviewed.dll", ModState.Enabled, file);
            Check(row.PackageIntegrity == null && DllPackage.RecheckStandaloneOwnership(directories, row, size)?.State ==
                DllPackage.PackageIntegrityState.Verified, "pending removal can verify exact standalone ownership from disk");
            File.WriteAllText(file, "other payload");
            Check(DllPackage.RecheckStandaloneOwnership(directories, row, size)?.State == DllPackage.PackageIntegrityState.Modified,
                "same-size changes cannot reuse previous standalone ownership at shutdown");
        }
        finally
        {
            File.Delete(receipt);
            File.Delete(file);
            Directory.Delete(directories.Ownership);
        }
    }

    private static void VerifyRetainedVariant(string folder, DllPackage.Asset example)
    {
        string path = Path.Combine(folder, "variant.stage");
        DllPackage.Asset StageFixture()
        {
            File.WriteAllText(path, "verified archive fixture");
            return example with { Digest = DllPackage.Digest(path), Size = new FileInfo(path).Length };
        }
        var asset = StageFixture();
        using (var archive = new DllPackage.VerifiedVariantArchive(path, asset, CancellationToken.None))
        {
            Reject(() => archive.Take(asset with { Url = new Uri("https://github.com/example/other/archive.zip") },
                CancellationToken.None).GetAwaiter().GetResult(), "variant selection requires the exact release URL");
            Check(archive.Take(asset, CancellationToken.None).GetAwaiter().GetResult() == path,
                "variant selection transfers ownership of the same staged file");
        }
        Check(File.Exists(path), "disposing the prior owner preserves a transferred stage");
        asset = StageFixture();
        using (var archive = new DllPackage.VerifiedVariantArchive(path, asset, CancellationToken.None))
        {
            File.WriteAllText(path, "tampered archive fixture");
            Reject(() => archive.Take(asset, CancellationToken.None).GetAwaiter().GetResult(),
                "changed staging bytes fail verification on reuse");
        }
        Check(!File.Exists(path), "a rejected stage is removed");
        asset = StageFixture();
        using var shutdown = new CancellationTokenSource();
        using var pending = new DllPackage.VerifiedVariantArchive(path, asset, shutdown.Token);
        shutdown.Cancel();
        Check(!File.Exists(path), "shutdown discards a held variant before the next game session");
    }

    private static void VerifyInstallationConfirmation(string stagedFile)
    {
        const System.Reflection.BindingFlags members = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        var type = typeof(ManagerMod);
        var manager = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        var operations = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        using var shutdown = new CancellationTokenSource();
        foreach (string name in new[] { "newInstalls", "compatibilityEntries", "staged", "removalPlans",
            "queuedPackageRepairs", "activationIntent" })
        {
            var field = type.GetField(name, members);
            field.SetValue(manager, Activator.CreateInstance(field.FieldType));
        }
        Set("operationEvents", operations);
        Set("shutdown", shutdown);
        Set("inventoryRefresh", System.Threading.Tasks.Task.FromResult(new List<ModRow>()));
        var page = type.GetField("addPage", members).FieldType;
        Set("addPage", Enum.Parse(page, "Review"));
        Set("reviewReturn", Enum.Parse(page, "Catalog"));
        Set("catalogSearch", "test search");
        Set("browseCategory", "Gameplay");
        Set("selectedSource", "community");
        var draftType = type.GetNestedType("InstallDraft", members);
        var identity = new DllPackage.PackageIdentity("Reviewed package", "Publisher", "1.0.0",
            "ReviewedPackage", Array.Empty<string>());
        var draft = Activator.CreateInstance(draftType, new object[] { "ReviewedPackage.dll", stagedFile,
            DllPackage.Digest(stagedFile), identity, "Local file", null, null, false, null, null, false, null });
        Set("draftInstall", draft);
        var confirm = type.GetMethod("QueueInstall", members);
        var queue = (System.Collections.IList)Read("newInstalls");
        confirm.Invoke(manager, null);
        Check((bool)Read("addBusy") && Read("addPage").ToString() == "Review" && queue.Count == 0,
            "confirmation keeps the review open and leaves the queue unchanged while checking staging");
        object request = Read("addRequest");
        confirm.Invoke(manager, null);
        Check(Equals(request, Read("addRequest")), "a second confirmation cannot start a concurrent installation");
        Action finish = null;
        if (!SpinWait.SpinUntil(() => operations.TryDequeue(out finish), TimeSpan.FromSeconds(10)))
            throw new IOException("The staged package check did not complete.");
        finish();
        Check(!(bool)Read("addBusy") && queue.Count == 1 && Read("addPage").ToString() == "Catalog",
            "one successful confirmation queues the reviewed package and returns to Browse");
        Check((string)Read("catalogSearch") == "test search" && (string)Read("browseCategory") == "Gameplay" &&
            (string)Read("selectedSource") == "community", "queuing retains Browse search, category and source");

        void Set(string name, object value) => type.GetField(name, members).SetValue(manager, value);
        object Read(string name) => type.GetField(name, members).GetValue(manager);
    }

    private static void VerifyNotificationDismissal(string folder)
    {
        string path = Path.Combine(folder, "dismissal-notifications.json");
        try
        {
            var store = new NotificationStore(path);
            store.Set("recovery", "Recovery required", "Review the retained transaction.", NotificationLevel.Error,
                action: "recovery");
            store.Set("pending", "Restart required", "A mod installation is queued.", NotificationLevel.Information, action: "pending");
            store.Set("catalog:unified", "Catalog unavailable", "HTTP 503", NotificationLevel.Warning);
            var catalog = store.VisibleItems.Find(item => item.Key == "catalog:unified");
            Check(NotificationStore.CanDismiss(catalog), "catalog failures offer Dismiss");
            store.Dismiss(catalog);
            Check(!catalog.Resolved && store.Items.Contains(catalog) && !store.VisibleItems.Contains(catalog) && !catalog.ToastPending,
                "Dismiss hides the notice and toast without resolving the underlying error");
            store.Set("catalog:unified", "Catalog unavailable", "HTTP 503", NotificationLevel.Warning);
            Check(!store.VisibleItems.Contains(catalog), "unchanged catalog failures stay dismissed");
            foreach (var item in store.VisibleItems.ToArray()) store.Dismiss(item);
            Check(store.VisibleItems.Count == 2 && store.VisibleItems.TrueForAll(item => !item.Resolved),
                "active recovery and restart notices remain visible and active");
            store.Save();
            store = new NotificationStore(path);
            catalog = store.Items.Find(item => item.Key == "catalog:unified");
            Check(catalog.Dismissed && !catalog.Resolved && !store.VisibleItems.Contains(catalog), "dismissal survives a restart");
            store.Set("catalog:unified", null, null, default);
            Check(catalog.Resolved, "a successful catalog check resolves the hidden failure");
            store.Set("catalog:unified", "Catalog unavailable", "HTTP 503", NotificationLevel.Warning);
            Check(store.VisibleItems.Contains(catalog) && !catalog.Resolved && catalog.ToastPending, "a later failure alerts again");

            store.Set("failure:Fixture.dll", "Mod operation failed", "The staged file changed.", NotificationLevel.Error,
                action: "details");
            var failed = store.VisibleItems.Find(item => item.Key == "failure:Fixture.dll");
            store.Dismiss(failed);
            store.Set("failure:Fixture.dll", "Mod operation failed", "The staged file changed.", NotificationLevel.Error,
                action: "details");
            Check(store.VisibleItems.Contains(failed) && !failed.Resolved, "an explicit failed retry can show the same error again");
            store.Set("failure:Fixture.dll", null, null, default);
            store.Dismiss(failed);
            Check(!store.Items.Contains(failed), "dismissing resolved history removes its record");
        }
        finally { File.Delete(path); }
    }

    private static void VerifyPersistentNotificationLifecycle(string folder)
    {
        string path = Path.Combine(folder, "persistent-notifications.json");
        string firstKey = NotificationStore.ManualDependencyPrefix + "Audit consumer|AssemblyProvider";
        string secondKey = NotificationStore.ManualDependencyPrefix + "Content consumer|contentprovider";
        var assembly = new ManualDependencyNotice("AssemblyProvider", "Provider.dll", "2.0.0.0", false, "example/provider");
        var content = new ManualDependencyNotice("contentprovider", "Provider.zip", null, false, "example/content");
        var originalTime = DateTimeOffset.UtcNow.AddDays(-1);
        ManagerNotification Legacy(string key, ManualDependencyNotice dependency) => new()
        {
            Key = key, Title = "Manual dependency installation required", Detail = "The candidate was rejected.",
            Level = NotificationLevel.Warning, Action = "dependency-releases", Dependency = dependency,
            Time = originalTime, Read = false, ToastPending = true
        };
        File.WriteAllText(path, JsonSerializer.Serialize(new NotificationStore.Snapshot
        {
            Items = new() { Legacy(firstKey, assembly), Legacy(secondKey, content), new ManagerNotification
            {
                Key = "recovery", Title = "Recovery required", Detail = "Retained plan", Action = "recovery",
                Level = NotificationLevel.Error, Time = originalTime, ToastPending = true
            } }
        }));

        var store = new NotificationStore(path);
        var historical = store.Items.FindAll(item => item.Key.StartsWith(NotificationStore.ManualDependencyPrefix, StringComparison.Ordinal));
        Check(historical.Count == 2 && historical.TrueForAll(item => item.Resolved && !item.ToastPending && item.Time == originalTime),
            "legacy manual assembly and content failures migrate quietly to history on startup");
        Check(store.Dirty && historical.TrueForAll(item => NotificationStore.CanDismiss(item) && NotificationStore.CanOpenAction(item)),
            "legacy history remains dismissible and retains the dependency release link");
        Check(store.Items.Exists(item => item.Key == firstKey && item.Dependency == assembly) &&
            store.Items.Exists(item => item.Key == secondKey && item.Dependency == content), "migration preserves both dependency records");
        store.Save();
        store = new NotificationStore(path);
        Check(!store.Dirty && store.Items.Find(item => item.Key == firstKey).Resolved, "migration persists across another startup");
        store.ClearAll();
        store.Save();
        store = new NotificationStore(path);
        Check(store.VisibleItems.Count == 1 && store.VisibleItems[0].Key == "recovery" && !store.VisibleItems[0].Resolved,
            "Clear All persists removal of both stale failures and retains active recovery");
        Check(store.Set(firstKey, "Manual dependency installation required", "Candidate failed again.", NotificationLevel.Warning,
            action: "dependency-releases", dependency: assembly), "an explicit new failed attempt creates fresh history");
        var retry = store.Items.Find(item => item.Key == firstKey);
        Check(retry.Resolved && !retry.Read && retry.ToastPending && NotificationStore.CanOpenAction(retry),
            "fresh failed attempt keeps its warning and release link without becoming an active dependency condition");
        store.ClearAll();
        store.Save();
        store = new NotificationStore(path);
        Check(!store.Items.Exists(item => item.Key == firstKey), "cleared retry history does not reappear in a new session");

        store.Set("failure:Removed.dll", "Mod operation failed", "Update blocked", NotificationLevel.Error, action: "details");
        store.Set("file-update:Disabled.dll", "Mod update blocked", "Local file rejected", NotificationLevel.Error, action: "manage");
        store.Set("catalog:unified", "Catalog unavailable", "HTTP 503", NotificationLevel.Warning);
        store.Set("pending", "Restart required", "Pending changes", NotificationLevel.Information, action: "pending");
        store.Save();
        store = new NotificationStore(path);
        store.ReconcileRemovedOperationFailures(new() { new("Installed disabled", "1.0.0", "Disabled.dll", ModState.Disabled, null) });
        Check(store.Items.Exists(item => item.Key == "failure:Removed.dll" && item.Resolved && !item.ToastPending),
            "a previous session's operation error resolves when its mod is no longer installed");
        Check(store.Items.Exists(item => item.Key == "file-update:Disabled.dll" && !item.Resolved),
            "a disabled installed mod retains its existing operation error");
        Check(store.Items.FindAll(item => item.Key is "recovery" or "pending" or "catalog:unified").TrueForAll(item => !item.Resolved),
            "inventory reconciliation leaves recovery, restart and catalog conditions active");
        store.Set("file-update:Disabled.dll", null, null, default);
        store.ClearAll();
        store.Save();
        store = new NotificationStore(path);
        Check(store.Items.Count == 3 && store.Items.TrueForAll(item => !item.Resolved),
            "successful retry and removal history stay cleared across sessions while active conditions remain");
    }

    private static void VerifyPublishedSourceIdentity()
    {
        const string canonical = "example-package";
        const string oldRepository = "example/old-name";
        const string newRepository = "example/new-name";
        const string file = "Example.dll";
        const string tag = "v1.2.0";
        string digest = new('A', 64);
        var ids = new DllPackage.CatalogReleaseIds(101, 102, 103);
        var published = new DllPackage.Asset("1.2.0", digest,
            new Uri($"https://github.com/{newRepository}/releases/download/{tag}/{file}"), 123, null)
            { ReleaseIds = ids };
        var candidate = new ReleaseChecks.Entry(newRepository, file, "Example", "1.2.0", null, null, true,
            false, "Catalog display name", null, true, null, tag)
            { UnifiedId = canonical, UnifiedReleaseAsset = published };
        var legacyUrl = new Uri($"https://github.com/{oldRepository}/releases/download/{tag}/{file}");
        var selected = published with { Url = legacyUrl, ReleaseIds = ids with { Repository = 0 } };
        var receipt = ReleaseChecks.VerifiedPackageSource(candidate, selected, oldRepository, file, digest);
        Check(receipt?.RepositoryId == 101 && receipt.ReleaseId == 102 && receipt.AssetId == 103,
            "a legacy download URL joins the catalog by exact GitHub release and asset IDs");
        Check(ReleaseChecks.VerifiedPackageSource(candidate, selected with { ReleaseIds = ids with { Asset = 104 } },
            oldRepository, file, digest) == null, "a same-name asset with different GitHub ID is unverified");
        Check(ReleaseChecks.VerifiedPackageSource(candidate, selected with { ReleaseIds = ids with { Release = 104 } },
            oldRepository, file, digest) == null, "a different GitHub release ID is unverified");
        Check(ReleaseChecks.VerifiedPackageSource(candidate, selected, oldRepository, file, new string('B', 64)) == null,
            "a different package SHA-256 prevents writing publisher evidence");
        Check(ReleaseChecks.VerifiedPackageSource(candidate, selected with { Digest = null }, oldRepository, file, digest) == null,
            "an asset without verified SHA-256 cannot produce publisher evidence");

        var row = new ModRow("Example", "1.2.0", file, ModState.Enabled, null);
        var source = new ReleaseChecks.SourceOptions(oldRepository, file, "", false);
        Check(ReleaseChecks.MatchUnified(row, source, new() { candidate }, requiredId: canonical,
            installedSource: receipt, verifiedInstalledRelease: candidate).Repository == newRepository,
            "a renamed source uses the same verified repository ID and canonical mod");
        var fork = candidate with
        {
            Repository = "fork/new-name",
            UnifiedReleaseAsset = published with { ReleaseIds = ids with { Repository = 104 } }
        };
        Check(ReleaseChecks.MatchUnified(row, source, new() { fork }, requiredId: canonical,
            installedSource: receipt).UnifiedId == null, "a fork is rejected even with the same filename and canonical label");
        Check(ReleaseChecks.MatchUnified(row, source, new() { candidate with { UnifiedId = "distinct-mod" } },
            requiredId: canonical, installedSource: receipt).UnifiedId == null,
            "an exact repository match cannot cross between mods in a shared repository");
    }

    private static void VerifyLoaderVersionSemantics()
    {
        var cases = new (string Required, string Installed, bool Exact, bool Expected)[]
        {
            ("0.7.2-ci.2388", "0.7.2-ci.2387", false, false),
            ("0.7.2-ci.2388", "0.7.2-ci.2388", false, true),
            ("0.7.2-ci.2388", "0.7.2", false, true),
            ("0.7.2-ci.2388", "0.7.3", false, true),
            ("0.7.2-ci.2388", "0.7.2", true, false),
            ("0.7.2-ci.2388", "0.7.2-ci.2388", true, true),
            ("0.7.3", "0.7.2", false, false),
            ("0.7.2", "0.7.2-rc.1", false, false),
            ("0.7.2", "0.7.3", true, false),
            ("0.7.2-alpha.2", "0.7.2-alpha.10", false, true),
            ("0.7.2-alpha.10", "0.7.2-beta.1", false, true),
            ("0.7.2-beta.9", "0.7.2-rc.1", false, true),
            ("0.7.2-rc.1", "0.7.2-preview.9", false, false)
        };
        foreach (var test in cases)
        {
            var requirement = LoaderVersionRequirement.Parse(test.Required, test.Exact);
            var actual = Semver.SemVersion.Parse(test.Installed);
            var official = new MelonLoader.VerifyLoaderVersionAttribute(test.Required, !test.Exact);
            Check(requirement.IsSatisfiedBy(actual) == test.Expected && official.IsCompatible(actual) == test.Expected,
                $"MelonLoader {(test.Exact ? "exact" : "minimum")} {test.Required} with {test.Installed}");
        }
        Check(LoaderVersionRequirement.Parse("not-a-version", false) == null, "invalid loader versions fail closed");
        using var module = ModuleDefinition.CreateModule("LoaderAttributeFixture", ModuleKind.Dll);
        var major = new CustomAttributeArgument(module.TypeSystem.Int32, 0);
        var minor = new CustomAttributeArgument(module.TypeSystem.Int32, 7);
        var patch = new CustomAttributeArgument(module.TypeSystem.Int32, 2);
        var qualified = new CustomAttributeArgument(module.TypeSystem.String, "rc.2");
        var minimum = new CustomAttributeArgument(module.TypeSystem.Boolean, true);
        var numeric = LoaderVersionRequirement.ReadAttribute(new[] { major, minor, patch, qualified, minimum });
        Check(numeric is { Exact: false } && numeric.Version.ToString() == "0.7.2-rc.2",
            "the numeric constructor retains its prerelease and minimum flag");
        var exact = LoaderVersionRequirement.ReadAttribute(new[] { major, minor, patch });
        Check(exact is { Exact: true } && exact.Version.ToString() == "0.7.2", "a constructor without the boolean is exact");
        Check(LoaderVersionRequirement.ReadAttribute(new[] { major, minor, patch, patch, minimum }) == null,
            "an unrecognized loader attribute constructor cannot lose its fourth argument");

        string digest = new('a', 64);
        string Catalog(string requirements) => "{\"schemaVersion\":1,\"mods\":[{\"id\":\"45f8e513-8994-4ec1-a85f-37d039f7bf26\"," +
            "\"repository\":\"example/example\",\"name\":\"Fixture\",\"status\":\"matched\",\"channels\":{\"stable\":{" +
            "\"tag\":\"v1.0.0\",\"version\":\"1.0.0\",\"packageMembership\":\"singleReleaseAsset\"," +
            "\"asset\":{\"name\":\"Fixture.dll\",\"size\":120,\"url\":\"https://github.com/example/example/releases/download/v1.0.0/Fixture.dll\"," +
            $"\"sha256\":\"{digest}\"}},\"packageMetadata\":{{\"assetSha256\":\"{digest}\",\"requirements\":{requirements}" +
            "}}}}]}";
        using var valid = JsonDocument.Parse(Catalog("[{\"kind\":\"minimum\",\"version\":\"0.7.2-ci.2388\"}]"));
        var entry = ReleaseChecks.ReadUnifiedEntries(valid.RootElement)[0];
        Check(!entry.UnsupportedLoaderRequirement && entry.LoaderRequirements.Length == 1 &&
            entry.LoaderRequirements[0].IsSatisfiedBy(Semver.SemVersion.Parse("0.7.2")),
            "the catalog preserves a verified CI loader minimum for the same comparison");
        using var invalid = JsonDocument.Parse(Catalog("[{\"kind\":\"exact\",\"version\":\"bad\"}]"));
        Check(ReleaseChecks.ReadUnifiedEntries(invalid.RootElement)[0].UnsupportedLoaderRequirement,
            "malformed catalog requirements are not silently omitted from dependency review");
    }

    private static void VerifyCatalogPluginProjections(DllPackage.Asset asset)
    {
        var unified = new ReleaseChecks.Entry("example/selecting-bad", "SelectingBad.dll", "Selecting Bad", "1.1.0",
            null, null, true, false, "TestAuthor", Array.Empty<string>(), true, null, Tag: "v1.1.0")
        {
            UnifiedId = "selecting-bad", InspectedAssetAssembly = "SelectingBad", UnifiedReleaseAsset = asset,
            PackageMembership = "singleReleaseAsset"
        };
        var community = unified with { Plugin = true };
        foreach (var pair in new[] { new List<ReleaseChecks.Entry> { community, unified }, new() { unified, community } })
            Check(ManagerMod.ResolveDependencyCatalogEntry(pair, unified.Name) == unified,
                "the exact standalone release reaches DLL target inspection regardless of projection order");
        var payloadChanged = community with { UnifiedReleaseAsset = asset with { Digest = new string('f', 64) } };
        Reject(() => ManagerMod.ResolveDependencyCatalogEntry(new() { unified, payloadChanged }, unified.Name),
            "matching identities cannot merge a different plugin hash");
        Reject(() => ManagerMod.ResolveDependencyCatalogEntry(new() { unified, payloadChanged with { Plugin = false } }, unified.Name),
            "matching mod roles cannot merge different verified hashes");
        Reject(() => ManagerMod.ResolveDependencyCatalogEntry(new() { unified, community with { UnifiedId = "another-package" } }, unified.Name),
            "a shared repository and filename cannot merge two canonical packages");
        Reject(() => ManagerMod.ResolveDependencyCatalogEntry(new() { unified, community with { Tag = "v1.0.0" } }, unified.Name),
            "different exact release tags cannot be treated as the same plugin");
        Reject(() => ManagerMod.ResolveDependencyCatalogEntry(new() { unified, community with { Repository = "example/other" } }, unified.Name),
            "different repositories cannot be treated as the same plugin");
    }

    private static void VerifyDependencyIdentity(string provider, string other, string folder)
    {
        var entry = new ReleaseChecks.Entry("example/winter-tools", "WinterTools.zip", "Winter's Tools", "1.1.0",
            null, null, true, false, "TestAuthor", Array.Empty<string>(), false, null)
        {
            UnifiedId = "winter-tools", CatalogAliases = new[] { "WintersTools" }, InspectedAssetAssembly = "SelectingBad"
        };
        var catalog = new List<ReleaseChecks.Entry> { entry };
        var alias = new DependencyRequirement("winter'stools");
        Check(ReleaseChecks.DependencyCatalogId(catalog, alias) == entry.UnifiedId,
            "punctuation and spacing resolve to a single catalog identity");
        var row = new ModRow("Winter's Tools", "1.1.0", "SelectingBad.dll", ModState.Disabled, provider)
            { PreparedDependencyId = entry.UnifiedId };
        var different = new ModRow("Unrelated mod", "1.1.0", "OtherMod.dll", ModState.Enabled, other)
            { PreparedDependencyId = "unrelated", PendingPackageChange = true };
        var inventory = new List<ModRow> { row, different };
        var matches = ReleaseChecks.ResolveDependencyProviders(catalog, inventory, alias);
        Check(matches.Count == 1 && matches[0] == row && matches[0].State == ModState.Disabled,
            "the recorded canonical identity finds the disabled provider without matching the CLR name");
        Check(ReleaseChecks.ResolveDependencyProviders(catalog, inventory,
            new DependencyRequirement(alias.Name, new Version(1, 0))).Count == 0,
            "a catalog alias cannot satisfy a CLR assembly reference");
        catalog.Add(entry with { UnifiedId = "other-package", Repository = "example/monorepo" });
        Reject(() => ReleaseChecks.DependencyCatalogId(catalog, alias), "ambiguous canonical aliases are rejected");
        catalog.RemoveAt(1);

        const string component = "RequiredContent.modcomponent";
        string file = Path.Combine(folder, component);
        File.WriteAllText(file, "owned resource fixture");
        string digest = DllPackage.Digest(file);
        var archive = new DllPackage.ArchiveLayout { Folder = "", Main = row.File,
            Files = new() { new(component, file, digest) } };
        var memberOwner = new ModRow(row.Name, row.Version, row.File, ModState.Enabled, provider)
            { PreparedPackage = archive, PreparedDependencyId = entry.UnifiedId };
        var requirement = new DependencyRequirement(component, ContentMember: true);
        Check(ReleaseChecks.ResolveDependencyProviders(catalog, new() { memberOwner, different }, requirement)
            .Find(item => item == memberOwner) != null, "the owned content member resolves to its package");
        Check(!DllPackage.HasVerifiedContentMember(different, component), "an unowned filename cannot satisfy a content requirement");
        var secondOwner = new ModRow(different.Name, different.Version, different.File, ModState.Disabled, other)
            { PendingPackageChange = true,
              PreparedPackage = new DllPackage.ArchiveLayout { Folder = "", Main = different.File, Files = archive.Files } };
        Check(ReleaseChecks.ResolveDependencyProviders(catalog, new() { memberOwner, secondOwner }, requirement).Count == 2,
            "ambiguous content owners remain distinguishable for the caller to reject");
        var asset = new DllPackage.Asset("1.1.0", new string('a', 64),
            new Uri("https://github.com/example/winter-tools/releases/download/v1.1.0/WinterTools.zip"), 32, null);
        catalog[0] = entry with { PackageMembership = "singleReleaseAsset", UnifiedReleaseAsset = asset,
            VerifiedContentMembers = new[] { "resources/" + component } };
        Check(ReleaseChecks.DependencyCatalogId(catalog, requirement) == entry.UnifiedId,
            "verified release member evidence maps its filename to the owning package");
        Reject(() => ReleaseChecks.ResolveDependencyProviders(catalog, new() { secondOwner }, requirement),
            "an identical member name owned by an unverified package fails a canonical requirement");
        File.WriteAllText(file, "changed resource fixture");
        Check(!DllPackage.HasVerifiedContentMember(memberOwner, component), "a changed content member hash is rejected");
    }

    private static void AuditCatalogDependencies(string snapshot)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(snapshot));
        var catalog = ReleaseChecks.ReadUnifiedEntries(document.RootElement);
        int total = 0, canonical = 0, withoutIdentity = 0, ambiguous = 0;
        foreach (var entry in catalog)
            foreach (string dependency in ReleaseChecks.CatalogRequiredNames(entry))
            {
                total++;
                try
                {
                    if (ReleaseChecks.DependencyCatalogId(catalog, new(dependency)) == null)
                    {
                        withoutIdentity++;
                        Console.WriteLine("NO CANONICAL ID " + entry.Name + " / " + dependency);
                    }
                    else canonical++;
                }
                catch (IOException)
                {
                    ambiguous++;
                    Console.WriteLine("AMBIGUOUS " + entry.Name + " / " + dependency);
                }
            }
        Console.WriteLine($"Catalog coverage: {document.RootElement.GetProperty("mods").GetArrayLength()} mods, " +
            $"{catalog.Count} entries, {total} requirements, {canonical} with a unique canonical ID, " +
            $"{withoutIdentity} without a canonical ID, {ambiguous} ambiguous.");
        Check(total == canonical + withoutIdentity + ambiguous && total > 0, "all catalog requirements were classified");
    }

    private static string MakeFixture(string folder, string template, string file, string assemblyName,
        string name, string version, string author, bool plugin = false)
    {
        using var original = AssemblyDefinition.ReadAssembly(template);
        using var assembly = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(assemblyName, new Version(1, 0)),
            assemblyName, ModuleKind.Dll);
        foreach (var source in original.CustomAttributes)
        {
            if (source.AttributeType.FullName != "MelonLoader.MelonInfoAttribute") continue;
            TypeDefinition entry = null;
            if (plugin)
            {
                entry = new TypeDefinition("Fixture", "Plugin", TypeAttributes.Public,
                    assembly.MainModule.ImportReference(typeof(MelonLoader.MelonPlugin)));
                assembly.MainModule.Types.Add(entry);
            }
            var attribute = new CustomAttribute(assembly.MainModule.ImportReference(source.Constructor));
            attribute.ConstructorArguments.Add(new CustomAttributeArgument(
                assembly.MainModule.ImportReference(source.Constructor.Parameters[0].ParameterType), entry));
            foreach (string value in new[] { name, version, author, "" })
                attribute.ConstructorArguments.Add(new CustomAttributeArgument(assembly.MainModule.TypeSystem.String, value));
            assembly.CustomAttributes.Add(attribute);
            break;
        }
        string output = Path.Combine(folder, file + ".dll");
        assembly.Write(output);
        return output;
    }
}

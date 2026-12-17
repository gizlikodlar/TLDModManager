using System;
using System.Collections.Generic;
using System.IO;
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

    public static void Main(string[] args)
    {
        var installed = ModVersion.Parse("1.1.0-test.1");
        Check(ModVersion.Parse("1.1.0") > installed, "Selecting Bad stable is an upgrade from test.1");
        Check(ModVersion.Parse("1.1.0-test.10") > ModVersion.Parse("1.1.0-test.2"), "numeric prerelease ordering");
        Check(ModVersion.Parse("1.1.0-alpha.beta") > ModVersion.Parse("1.1.0-alpha.1"), "letters sort above numeric identifiers");
        Check(ModVersion.Parse("1.1.0-alpha.1") > ModVersion.Parse("1.1.0-alpha"), "longer prerelease sorts higher");
        Check(ModVersion.Parse("v1.1.0+build.1") == ModVersion.Parse("1.1.0+build.2"), "build metadata does not affect precedence");
        Check(ModVersion.Parse("1.1.0-test.01") == null, "invalid numeric prerelease rejected");
        Check(ModVersion.Parse("1.1.0.0") == ModVersion.Parse("1.1.0"), "legacy four-part version remains supported");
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
        try
        {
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
        }
        finally
        {
            File.Delete(Path.Combine(folder, "local.dll"));
            File.Delete(Path.Combine(folder, "stable.dll"));
            File.Delete(Path.Combine(folder, "wrong.dll"));
            File.Delete(Path.Combine(folder, "author.dll"));
            Directory.Delete(folder);
        }
        Console.WriteLine($"{passed}/{passed} passed");
    }

    private static string MakeFixture(string folder, string template, string file, string assemblyName,
        string name, string version, string author)
    {
        using var original = AssemblyDefinition.ReadAssembly(template);
        using var assembly = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(assemblyName, new Version(1, 0)),
            assemblyName, ModuleKind.Dll);
        foreach (var source in original.CustomAttributes)
        {
            if (source.AttributeType.FullName != "MelonLoader.MelonInfoAttribute") continue;
            var attribute = new CustomAttribute(assembly.MainModule.ImportReference(source.Constructor));
            attribute.ConstructorArguments.Add(new CustomAttributeArgument(
                assembly.MainModule.ImportReference(source.Constructor.Parameters[0].ParameterType), null));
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

using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using MiyaIsland.Services;

namespace MiyaIsland.Windows.Tests;

public sealed class UninstallTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(
        Path.GetTempPath(), "Miya's 卸载 " + Guid.NewGuid().ToString("N"))).FullName;
    private string Manifest => Path.Combine(_root, "Notices", "SHA256.txt");

    private string Add(string name)
    {
        var file = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, name);
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))).Replace("-", "") + "  " + name;
    }

    public UninstallTests()
    {
        var items = new[] { Add("MiyaIsland.exe"), Add("MiyaIsland.exe.config"), Add("Notices/PocketUpdate.txt"),
            Add("先看这里.txt"), Add("lib/Example.dll") };
        File.WriteAllLines(Manifest, items);
        Add("vps.json");
        Add("lib/my-notes.txt");
        File.AppendAllText(Path.Combine(_root, "先看这里.txt"), "my own notes");
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData("lib/../../mine.dll")]
    [InlineData("vps.json")]
    [InlineData("MiyaIsland.exe")]
    [InlineData("Notices/SHA256.txt")]
    public void RejectUntrustedOrDuplicateEntries(string path)
    {
        File.AppendAllText(Manifest, new string('a',64) + "  " + path);
        Assert.Throws<InvalidDataException>(() => PocketUninstall.Plan(_root));
    }

    [Fact]
    public void StopIfExecutableChanged()
    {
        File.AppendAllText(Path.Combine(_root, "MiyaIsland.exe"), "changed");
        Assert.Throws<InvalidDataException>(() => PocketUninstall.Plan(_root));
    }

    // Exercise the actual Windows PowerShell 5.1 handoff code on fixtures, without
    // starting Island, editing the user's Run key or using the real Recycle Bin.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StagingKeepsPersonalFilesAndRollsBackOnLock(bool locked)
    {
        string[] entries = PocketUninstall.Plan(_root);
        Assert.Equal(5, entries.Length);
        var script = PocketUninstall.Script();
        string source = script.Substring(0, script.IndexOf("# The installation path", StringComparison.Ordinal));
        var info = PocketUninstall.Worker(source +
            "\nMove-PocketFiles $env:TEST_ROOT $env:TEST_STAGE ($env:MIYA_REMOVE_LIST.Split([char]10))\n");
        var stage = Path.Combine(_root, "stage");
        info.EnvironmentVariables["TEST_ROOT"] = _root;
        info.EnvironmentVariables["TEST_STAGE"] = stage;
        info.EnvironmentVariables["MIYA_REMOVE_LIST"] = string.Join("\n", entries);
        info.RedirectStandardError = true;
        using var handle = locked ? File.Open(Path.Combine(_root, "lib", "Example.dll"), FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        using var proc = Process.Start(info)!;
        Assert.True(proc.WaitForExit(30000));
        string error = proc.StandardError.ReadToEnd();
        Assert.True((proc.ExitCode == 0) == !locked, error);
        Assert.True(Directory.Exists(stage), error);
        foreach (var entry in entries)
        {
            string name = entry.Substring(66);
            Assert.Equal(locked, File.Exists(Path.Combine(_root, name)));
            Assert.Equal(!locked, File.Exists(Path.Combine(stage, name)));
        }
        foreach (var file in new[] { "vps.json", "先看这里.txt", "lib/my-notes.txt" })
            Assert.True(File.Exists(Path.Combine(_root, file)));
    }

    [Fact]
    public void NoRemovalWithoutTheRealParentAndConfirmation()
    {
        var info = PocketUninstall.Worker(PocketUninstall.Script());
        info.EnvironmentVariables["MIYA_REMOVE_PARENT"] = Process.GetCurrentProcess().Id.ToString();
        info.RedirectStandardError = true;
        using var proc = Process.Start(info)!;
        Assert.True(proc.WaitForExit(30000));
        Assert.Equal("", proc.StandardError.ReadToEnd());
        Assert.Equal(1, proc.ExitCode);
        Assert.True(File.Exists(Manifest));
    }
}

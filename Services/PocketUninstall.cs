using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace MiyaIsland.Services;

internal static class PocketUninstall
{
    private const string Manifest = "Notices/SHA256.txt";
    private static string Hash(Stream input)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
    }

    // The manifest comes from the package, so validate names independently. A modified
    // notice or library is user data for removal purposes. Never enumerate the user's files.
    internal static string[] Plan(string root)
    {
        void RejectLink(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("请勿从链接目录卸载");
        }

        RejectLink(root);
        RejectLink(Path.Combine(root, "Notices"));
        var manifest = Path.Combine(root, Manifest);
        RejectLink(manifest);
        var bytes = File.ReadAllBytes(manifest);
        if (bytes.Length > 16384) throw new InvalidDataException();
        var entries = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in System.Text.Encoding.UTF8.GetString(bytes).Split('\n'))
        {
            var item = line.TrimEnd('\r');
            if (item.Length == 0) continue;
            if (item.Length < 67 || item.Substring(64, 2) != "  " || !item.Take(64).All(Uri.IsHexDigit))
                throw new InvalidDataException();
            var name = item.Substring(66);
            if (!PocketFiles.Allowed(name) || !names.Add(name) || name.Equals(Manifest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            var path = Path.Combine(root, name);
            if (!File.Exists(path)) continue;
            RejectLink(Path.GetDirectoryName(path)!);
            RejectLink(path);
            using var file = File.OpenRead(path);
            if (string.Equals(Hash(file), item.Substring(0, 64), StringComparison.OrdinalIgnoreCase))
                entries.Add(item);
        }
        if (!entries.Any(line => line.Substring(66) == PocketFiles.Exe) ||
            !entries.Any(line => line.Substring(66) == "Notices/PocketUpdate.txt"))
            throw new InvalidDataException("程序与便携包清单不匹配");
        entries.Add(Hash(new MemoryStream(bytes)) + "  " + Manifest);
        return entries.ToArray();
    }

    internal static string Script()
    {
        using var stream = typeof(PocketUninstall).Assembly.GetManifestResourceStream("MiyaIsland.PocketUninstall.ps1")
            ?? throw new InvalidOperationException();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static ProcessStartInfo Worker(string script)
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        // Use only static script text. All paths, including non-ASCII and spaces, stay data.
        if (script.Contains("\"")) throw new InvalidDataException();
        return new ProcessStartInfo
        {
            FileName = Path.Combine(system, @"WindowsPowerShell\v1.0\powershell.exe"),
            WorkingDirectory = system,
            Arguments = "-NoProfile -NonInteractive -Command \"" + script + "\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };
    }

    internal static async Task PrepareAsync(Func<bool> blocked)
    {
        var root = AppDomain.CurrentDomain.BaseDirectory;
        var entries = await Task.Run(() => Plan(root));
        using var self = Process.GetCurrentProcess();
        if (!string.Equals(self.MainModule?.FileName, Path.Combine(root, PocketFiles.Exe), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        string id = Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\MiyaIsland.Remove.Ready." + id);
        using var go = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\MiyaIsland.Remove.Go." + id);
        var info = Worker(Script());
        info.EnvironmentVariables["MIYA_REMOVE_LIST"] = string.Join("\n", entries);
        info.EnvironmentVariables["MIYA_REMOVE_PARENT"] = self.Id.ToString();
        info.EnvironmentVariables["MIYA_REMOVE_ID"] = id;
        using var child = Process.Start(info) ?? throw new IOException();
        bool waiting = await Task.Run(() =>
        {
            for (int i = 0; i < 150 && !child.HasExited; i++)
                if (ready.WaitOne(100)) return true;
            return false;
        });
        if (!waiting || blocked() || child.HasExited) throw new IOException();
        go.Set();
    }
}

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;

namespace MiyaIsland.Services;

// The verified staged copy doubles as the installer. Its normal startup (tray, settings,
// transfer, music) is bypassed. No scripts, elevation, or arbitrary target path arguments.
internal static class PocketInstaller
{
    internal const string Apply = "--apply-pocket";
    private const string Restart = "--pocket-started";
    private const string Prefix = ".miya-update-";
    private static string Root => AppDomain.CurrentDomain.BaseDirectory;
    private static string Work(string root, string id) => Path.Combine(root, Prefix + id);
    private static string Stage(string root, string id) => Path.Combine(Work(root, id), "MiyaIsland");
    private static string Signal(string id, string phase) => @"Local\MiyaIsland." + id + "." + phase;
    private static EventWaitHandle NewEvent(string id, string phase) =>
        new(false, EventResetMode.ManualReset, Signal(id, phase));

    private static Process Launch(string dir, string args = "") => Process.Start(new ProcessStartInfo
    {
        FileName = Path.Combine(dir, PocketFiles.Exe), Arguments = args,
        UseShellExecute = false, WorkingDirectory = dir
    }) ?? throw new IOException(L10n.T("未能启动小岛", "Could not start Miya Island."));

    private static bool SameExe(Process process, string dir) => string.Equals(
        process.MainModule?.FileName, Path.Combine(dir, PocketFiles.Exe), StringComparison.OrdinalIgnoreCase);

    private static bool WaitFor(EventWaitHandle signal, Process process, int seconds)
    {
        for (var i = 0; i < seconds * 10; i++)
        {
            if (signal.WaitOne(100)) return true;
            if (process.HasExited) return false;
        }
        return false;
    }

    internal static async Task BeginAsync(PocketRelease release, byte[] zip, Func<bool> busy)
    {
        var id = Guid.NewGuid().ToString("N");
        var work = Work(Root, id);
        var stage = Stage(Root, id);
        using var self = Process.GetCurrentProcess();
        if (!SameExe(self, Root)) throw new IOException(L10n.T("请使用原名 MiyaIsland.exe 启动小岛", "Launch the app using its original filename, MiyaIsland.exe."));
        using var ready = NewEvent(id, "ready");
        using var go = NewEvent(id, "go");
        Directory.CreateDirectory(work);
        try
        {
            await Task.Run(() =>
            {
                release.Verify(zip);
                PocketFiles.Extract(zip, stage);
                var assembly = AssemblyName.GetAssemblyName(Path.Combine(stage, PocketFiles.Exe));
                if (assembly.Name != "MiyaIsland" || assembly.Version?.ToString(3) != release.Version.ToString())
                    throw new InvalidDataException(L10n.T("安装包版本不匹配", "Update package version mismatch."));
            });
            using var worker = Launch(stage, $"{Apply} {self.Id} {id}");
            if (!await Task.Run(() => WaitFor(ready, worker, 20)) || worker.HasExited)
                throw new IOException(L10n.T("新版未能启动，当前版本已保留", "New version failed to start. Current version kept."));
            if (busy()) throw new IOException(L10n.T("请先结束互传，再重启更新", "Finish any active transfer before restarting to update."));
            go.Set();
        }
        catch
        {
            TryDelete(work);
            throw;
        }
    }

    internal static void RunWorker(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[1], out var pid) || !Guid.TryParseExact(args[2], "N", out _)) return;
        try { L10n.Apply(new AppearanceSettingsService().Load().EffectiveLanguage); } catch { }
        string id = args[2];
        var root = new DirectoryInfo(Root).Parent?.Parent?.FullName;
        if (root == null) return;
        using var self = Process.GetCurrentProcess();
        if (!SameExe(self, Stage(root, id))) return;
        var backup = Path.Combine(Work(root, id), "previous");
        try
        {
            using var parent = Process.GetProcessById(pid);
            if (!SameExe(parent, root)) return;
            using var ready = EventWaitHandle.OpenExisting(Signal(id, "ready"));
            using var go = EventWaitHandle.OpenExisting(Signal(id, "go"));
            Directory.CreateDirectory(backup);
            ready.Set();
            if (!go.WaitOne(30000)) return;
            if (!parent.WaitForExit(30000))
            {
                MessageBox.Show(L10n.T("旧版仍在运行，未更改程序文件。", "The previous version is still running. No files were changed."), "Miya Island");
                return;
            }
        }
        catch (Exception) { return; } // No active handoff: never touch the installation.

        try
        {
            using var started = NewEvent(id, "started");
            bool confirmed = false;
            PocketFiles.Install(Root, root, backup, () =>
            {
                using var next = Launch(root, $"{Restart} {self.Id} {id}");
                confirmed = WaitFor(started, next, 40);
                if (!confirmed && next.HasExited) throw new IOException(L10n.T("新版启动失败", "New version failed to start."));
            });
            // Never roll back over a live process. Keep its backup if startup was unusually slow.
            if (confirmed) TryDelete(backup);
            else MessageBox.Show(L10n.T("新版启动时间较长，已保留旧版备份。\n", "The new version took longer to start. A backup of the previous version was kept:\n") + backup, "Miya Island");
        }
        catch (AggregateException)
        {
            MessageBox.Show(L10n.T("有文件被占用，旧版未能完全恢复。请保留备份并重新解压便携包。\n", "Some files are in use and could not be fully restored. Keep the backup and re-extract the portable package:\n") + backup, "Miya Island");
        }
        catch (Exception)
        {
            MessageBox.Show(L10n.T("更新未完成，已恢复旧版。请检查文件夹权限和磁盘空间后重试。", "Update did not complete and the previous version was restored. Check folder permissions and disk space, then retry."), "Miya Island");
            try { Launch(root).Dispose(); } catch (Exception) { MessageBox.Show(L10n.T("请重新打开 MiyaIsland.exe。", "Reopen MiyaIsland.exe.")); }
        }
    }

    internal static bool Confirm(string[] args)
    {
        if (args.Length != 3 || args[0] != Restart || !int.TryParse(args[1], out var pid) ||
            !Guid.TryParseExact(args[2], "N", out _)) return false;
        string id = args[2];
        try
        {
            using var started = EventWaitHandle.OpenExisting(Signal(id, "started"));
            var worker = Process.GetProcessById(pid);
            if (!SameExe(worker, Stage(Root, id))) { worker.Dispose(); return false; }
            started.Set();
            _ = Task.Run(() =>
            {
                using (worker)
                {
                    if (worker.WaitForExit(30000) && !Directory.Exists(Path.Combine(Work(Root, id), "previous")))
                        TryDelete(Work(Root, id));
                }
            });
            return true;
        }
        catch (Exception) { return false; }
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, true); } catch (Exception) { /* Locked or in use. */ }
    }
}

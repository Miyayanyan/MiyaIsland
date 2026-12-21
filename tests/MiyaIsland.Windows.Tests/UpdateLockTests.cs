using System.IO;
using MiyaIsland.Services;

namespace MiyaIsland.Windows.Tests;

public class UpdateLockTests
{
    [Fact]
    public void LockedExecutableRestoresPreviouslyReplacedFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "Miya test " + Guid.NewGuid());
        try
        {
            var stage = Directory.CreateDirectory(Path.Combine(root, "stage")).FullName;
            var backup = Directory.CreateDirectory(Path.Combine(root, "backup")).FullName;
            var exe = Path.Combine(root, PocketFiles.Exe);
            var config = exe + ".config";
            File.WriteAllText(exe, "previous");
            File.WriteAllText(config, "previous");
            File.WriteAllText(Path.Combine(stage, PocketFiles.Exe), "updated");
            File.WriteAllText(Path.Combine(stage, PocketFiles.Exe + ".config"), "updated");
            using (File.Open(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var error = Record.Exception(() => PocketFiles.Install(stage, root, backup,
                    () => throw new InvalidOperationException("must not restart")));
                Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
            }
            Assert.Equal("previous", File.ReadAllText(exe));
            Assert.Equal("previous", File.ReadAllText(config));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}

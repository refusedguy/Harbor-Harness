using Harbor.Ipc.Protocol;

namespace Harbor.Ipc.Tests;

/// <summary>
///     PSK file durability and permissions: bootstrap only on a genuinely
///     missing file, fail loudly on empty/unreadable files, and save with
///     owner-only permissions from creation.
/// </summary>
public class PskStoreTests
{
    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "harbor-psk-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Test]
    public async Task LoadOrBootstrap_EmptyFile_FailsAndDoesNotRegenerate()
    {
        string dir = NewTempDir();
        try
        {
            string path = Path.Combine(dir, "daemon.psk");
            await File.WriteAllTextAsync(path, string.Empty);

            var result = PskStore.LoadOrBootstrap(path);

            await Assert.That(result.IsFailure).IsTrue();
            await Assert.That(result.Error).Contains("empty");
            await Assert.That(File.ReadAllText(path)).IsEqualTo(string.Empty);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task LoadOrBootstrap_UnreadableOrDirectoryPath_FailsWithoutReplacingIt()
    {
        string dir = NewTempDir();
        try
        {
            string path = Path.Combine(dir, "daemon.psk");
            Directory.CreateDirectory(path);

            var result = PskStore.LoadOrBootstrap(path);

            await Assert.That(result.IsFailure).IsTrue();
            await Assert.That(Directory.Exists(path)).IsTrue();
            await Assert.That(File.Exists(path)).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;
        }

        string dir2 = NewTempDir();
        try
        {
            string path = Path.Combine(dir2, "daemon.psk");
            await File.WriteAllTextAsync(path, "existing-pairing-key");
            File.SetUnixFileMode(path, UnixFileMode.None);

            var result = PskStore.LoadOrBootstrap(path);

            await Assert.That(result.IsFailure).IsTrue();
            await Assert.That(result.Error).Contains("Cannot read");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            await Assert.That(File.ReadAllText(path)).IsEqualTo("existing-pairing-key");
        }
        finally
        {
            Directory.Delete(dir2, recursive: true);
        }
    }

    [Test]
    public async Task LoadOrBootstrap_MissingFile_BootstrapsOnce()
    {
        string dir = NewTempDir();
        try
        {
            string path = Path.Combine(dir, "daemon.psk");
            await Assert.That(File.Exists(path)).IsFalse();

            var first = PskStore.LoadOrBootstrap(path);

            await Assert.That(first.IsSuccess).IsTrue();
            await Assert.That(first.Value.Length).IsGreaterThan(0);
            await Assert.That(File.Exists(path)).IsTrue();
            var loaded = PskStore.Load(path);
            await Assert.That(loaded.IsSuccess).IsTrue();
            await Assert.That(loaded.Value).IsEqualTo(first.Value);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task Save_WritesOwnerOnlyModeAndLeavesNoTempFiles()
    {
        string dir = NewTempDir();
        try
        {
            string path = Path.Combine(dir, "daemon.psk");

            var saved = PskStore.Save(path, "secret-key");
            await Assert.That(saved.IsSuccess).IsTrue();
            await Assert.That(File.ReadAllText(path)).IsEqualTo("secret-key");

            if (!OperatingSystem.IsWindows())
            {
                UnixFileMode mode = File.GetUnixFileMode(path);
                await Assert.That(mode.HasFlag(UnixFileMode.UserRead)).IsTrue();
                await Assert.That(mode.HasFlag(UnixFileMode.UserWrite)).IsTrue();
                await Assert.That(mode.HasFlag(UnixFileMode.GroupRead)).IsFalse();
                await Assert.That(mode.HasFlag(UnixFileMode.GroupWrite)).IsFalse();
                await Assert.That(mode.HasFlag(UnixFileMode.OtherRead)).IsFalse();
                await Assert.That(mode.HasFlag(UnixFileMode.OtherWrite)).IsFalse();
            }

            string[] entries = Directory.GetFiles(dir);
            await Assert.That(entries.Length).IsEqualTo(1);
            await Assert.That(entries[0]).IsEqualTo(path);

            // Overwrite goes through the same restricted temp+move path.
            var replaced = PskStore.Save(path, "new-key");
            await Assert.That(replaced.IsSuccess).IsTrue();
            await Assert.That(File.ReadAllText(path)).IsEqualTo("new-key");
            if (!OperatingSystem.IsWindows())
            {
                UnixFileMode mode = File.GetUnixFileMode(path);
                await Assert.That(mode.HasFlag(UnixFileMode.UserRead)).IsTrue();
                await Assert.That(mode.HasFlag(UnixFileMode.UserWrite)).IsTrue();
                await Assert.That(mode.HasFlag(UnixFileMode.GroupRead)).IsFalse();
                await Assert.That(mode.HasFlag(UnixFileMode.OtherRead)).IsFalse();
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

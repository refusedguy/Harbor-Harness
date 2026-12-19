using System.Security.Cryptography;
using Harbor.Abstractions.Extensions;

namespace Harbor.Abstractions.Tests;

public class FileFormatHelperTests
{
    private static string NewDir() =>
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"harbor-format-{Guid.NewGuid():N}")).FullName;

    [Test]
    public async Task AtomicWrite_CleansTempAndRefusesOverwrite()
    {
        string dir = NewDir();
        try
        {
            string path = Path.Combine(dir, "target.bin");
            AtomicFile.WriteAllBytes(path, new byte[] { 1, 2 }, uniqueTemp: true);
            await Assert.That((await File.ReadAllBytesAsync(path)).SequenceEqual(new byte[] { 1, 2 })).IsTrue();

            bool threw = false;
            try
            {
                AtomicFile.WriteAllBytes(path, new byte[] { 9 }, overwrite: false);
            }
            catch (IOException)
            {
                threw = true;
            }

            await Assert.That(threw).IsTrue();
            await Assert.That((await File.ReadAllBytesAsync(path)).SequenceEqual(new byte[] { 1, 2 })).IsTrue();
            await Assert.That(Directory.GetFiles(dir, "*.tmp")).IsEmpty();

            string textPath = Path.Combine(dir, "target.txt");
            AtomicFile.WriteAllText(textPath, "hello");
            await Assert.That(await File.ReadAllTextAsync(textPath)).IsEqualTo("hello");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task StreamedWrite_DiscardAndCancel_LeaveNoTemp()
    {
        string dir = NewDir();
        try
        {
            string path = Path.Combine(dir, "target.txt");
            await AtomicFile.WriteAsync(path, static async (stream, token) =>
            {
                await stream.WriteAsync(new byte[] { 1, 2, 3 }, token);
                return false;
            });
            await Assert.That(File.Exists(path)).IsFalse();
            await Assert.That(Directory.GetFiles(dir, "*.tmp")).IsEmpty();

            bool cancelled = false;
            try
            {
                await AtomicFile.WriteAsync(path, static (_, _) =>
                    Task.FromException<bool>(new OperationCanceledException()));
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }

            await Assert.That(cancelled).IsTrue();
            await Assert.That(Directory.GetFiles(dir, "*.tmp")).IsEmpty();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task DigestFormat_PreservesCaseAndTruncation()
    {
        byte[] data = "harbor"u8.ToArray();
        byte[] hash = SHA256.HashData(data);
        await Assert.That(DigestFormat.Sha256(data, upperCase: true)).IsEqualTo(Convert.ToHexString(hash));
        await Assert.That(DigestFormat.Sha256(data)).IsEqualTo(Convert.ToHexString(hash).ToLowerInvariant());
        await Assert.That(DigestFormat.Sha256(data, upperCase: true, maxHexChars: 16))
            .IsEqualTo(Convert.ToHexString(hash, 0, 8));
        await Assert.That(DigestFormat.Hex(hash, upperCase: true, maxHexChars: 12))
            .IsEqualTo(Convert.ToHexString(hash, 0, 6));
        await Assert.That(DigestFormat.Hex(hash, maxHexChars: 12))
            .IsEqualTo(Convert.ToHexString(hash, 0, 6).ToLowerInvariant());
    }
}

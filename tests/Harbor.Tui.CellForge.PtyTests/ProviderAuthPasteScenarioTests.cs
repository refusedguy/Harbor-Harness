using System.Text.Json;
using TUnit.Assertions;

namespace Harbor.Tui.CellForge.PtyTests;

/// <summary>
///     W16 owner repro: /providers opens the master-detail auth modal, a
///     bracketed paste containing o/c/q letters and a newline lands only in the
///     masked field (never the composer), and Enter saves the trimmed key through
///     AuthStore into ~/.harbor/config.json -> apiKeys.
/// </summary>
public sealed class ProviderAuthPasteScenarioTests : CellForgePtyScenarioBase
{
    [Test]
    [Timeout(60_000)]
    public async Task Providers_PasteKeyWithOcqAndNewline_StaysInMaskedField_AndEnterSaves()
    {
        Server.SetResponse("test-model", "ok");
        await StartAppAsync(100, 30).ConfigureAwait(false);
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("model: mock/test-model", StringComparison.Ordinal))).ConfigureAwait(false);

        SubmitLine("/providers");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("Open key page", StringComparison.Ordinal))
                && l.Any(x => x.Contains("PROVIDERS", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        Session.SendKey("\x1b[200~  sk-o,c,q\n  \x1b[201~");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("•", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        string beforeSave = ScreenText;
        await Assert.That(beforeSave.Contains("sk-o,c,q", StringComparison.Ordinal)).IsFalse()
            .Because($"the key must stay masked before saving; screen:\n{beforeSave}");
        await Assert.That(Server.RequestCount).IsEqualTo(0);

        Session.SendKey("\r");
        _ = await WaitForScreenAsync(
            l => l.Any(x => x.Contains("Key saved", StringComparison.Ordinal))
                && l.Any(x => x.Contains("fingerprint:", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        string configPath = Path.Combine(TempHome, ".harbor", "config.json");
        _ = await WaitForScreenAsync(
            _ => File.Exists(configPath),
            TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using JsonDocument doc = JsonDocument.Parse(await File.ReadAllTextAsync(configPath).ConfigureAwait(false));
        await Assert.That(doc.RootElement.TryGetProperty("apiKeys", out JsonElement keys)).IsTrue();
        await Assert.That(keys.TryGetProperty("kilocode", out JsonElement key)).IsTrue();
        await Assert.That(key.GetString()).IsEqualTo("sk-o,c,q");
        await Assert.That(Server.RequestCount).IsEqualTo(0);
    }
}

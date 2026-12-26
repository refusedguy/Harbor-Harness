using System.Text;
using CSharpFunctionalExtensions;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Tests;

public sealed class ProviderAuthOverlayTests
{
    private sealed class RecordingLauncher : IUrlLauncher
    {
        public Result Next { get; set; } = Result.Success();
        public List<string> Urls { get; } = [];

        public Result Launch(string url)
        {
            Urls.Add(url);
            return Next;
        }
    }

    private static ProviderAuthProvider OpenRouter(bool hasKey = false, string? keyPage = "https://openrouter.ai/keys") =>
        new("openrouter", "OpenRouter", "Multi-provider router", true, hasKey,
            KeyPageUrl: keyPage,
            SetupHint: "Get a key at https://openrouter.ai",
            Fingerprint: hasKey ? new ProviderKeyFingerprint(24, "4f2c") : null);

    private static ProviderAuthProvider Kilocode() =>
        new("kilocode", "Kilo Code Gateway", "Gateway", true,
            KeyPageUrl: "https://kilo.ai");

    private static ProviderAuthProvider Ollama() =>
        new("ollama", "Ollama (local)", "Local inference", false,
            KeyPageUrl: "https://ollama.ai");

    private static void Type(ProviderAuthOverlay overlay, string text)
    {
        foreach (char c in text)
        {
            _ = overlay.HandleKey(KeyEvent.Char(new Rune(c)));
        }
    }

    private static KeyEvent Enter() => KeyEvent.Simple(KeyCode.Enter);
    private static KeyEvent Esc() => KeyEvent.Simple(KeyCode.Escape);
    private static KeyEvent Tab(KeyModifiers mods = KeyModifiers.None) => KeyEvent.Simple(KeyCode.Tab, mods);

    private static string Art(ProviderAuthOverlay overlay, int width = 108, int height = 34)
    {
        var buffer = TestRender.Buffer(width, height);
        overlay.Paint(buffer, new Rect(0, 0, width, height));
        return TestRender.Art(buffer);
    }

    private static (int Column, int Row) FindText(string art, string needle)
    {
        string[] lines = art.Split('\n');
        for (int y = 0; y < lines.Length; y++)
        {
            int x = lines[y].IndexOf(needle, StringComparison.Ordinal);
            if (x >= 0)
            {
                return (x + Math.Min(2, needle.Length - 1), y);
            }
        }

        throw new InvalidOperationException($"'{needle}' not found in art:\n{art}");
    }

    [Test]
    public async Task Entry_MaskedField_SavesToSaved_WithFingerprintAndStoragePath()
    {
        var overlay = new ProviderAuthOverlay();
        overlay.Show([Kilocode(), OpenRouter()], "openrouter");

        await Assert.That(overlay.Visible).IsTrue();
        await Assert.That(overlay.StateMachine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(overlay.StateMachine.SelectedProviderId).IsEqualTo("openrouter");
        await Assert.That(overlay.FocusTarget).IsEqualTo(ProviderAuthFocusTarget.KeyField);
        await Assert.That(overlay.Method).IsEqualTo(ProviderAuthMethod.ApiKey);

        Type(overlay, "sk-secret-4f2c");
        await Assert.That(overlay.StateMachine.KeyLength).IsEqualTo("sk-secret-4f2c".Length);
        await Assert.That(overlay.StateMachine.KeyFieldMask).IsEqualTo(new string('•', overlay.StateMachine.KeyLength));

        string entryArt = Art(overlay);
        await Assert.That(entryArt.Contains("sk-secret", StringComparison.Ordinal)).IsFalse()
            .Because("the key must only render as bullets during entry");
        await Assert.That(entryArt.Contains("Open key page", StringComparison.Ordinal)).IsTrue();
        await Assert.That(entryArt.Contains("https://openrouter.ai/keys", StringComparison.Ordinal)).IsTrue();
        await Assert.That(entryArt.Contains("~/.harbor/config.json", StringComparison.Ordinal)).IsTrue();
        await Assert.That(entryArt.Contains("apiKeys.openrouter", StringComparison.Ordinal)).IsTrue();

        _ = overlay.HandleKey(Enter());
        ProviderAuthSaveRequest? pending = overlay.StateMachine.TakePendingSave();
        await Assert.That(pending).IsNotNull();
        ProviderAuthSaveRequest request = pending!;
        await Assert.That(request).IsEqualTo(new ProviderAuthSaveRequest("openrouter", "sk-secret-4f2c"));
        await Assert.That(overlay.StateMachine.State).IsEqualTo(ProviderAuthState.Saving);
        await Assert.That(Art(overlay).Contains("Saving key…", StringComparison.Ordinal)).IsTrue();

        overlay.StateMachine.CompleteSave(request.ProviderId, request.Key);

        await Assert.That(overlay.StateMachine.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(overlay.StateMachine.Providers.Single(p => p.Id == "openrouter").Status).IsEqualTo(ProviderAuthStatus.Ok);
        string savedArt = Art(overlay);
        await Assert.That(savedArt.Contains("✓ Key saved", StringComparison.Ordinal)).IsTrue();
        await Assert.That(savedArt.Contains("fingerprint: length 14 · last4 4f2c", StringComparison.Ordinal)).IsTrue();
        await Assert.That(savedArt.Contains("stored: ~/.harbor/config.json → apiKeys.openrouter", StringComparison.Ordinal)).IsTrue();
        await Assert.That(savedArt.Contains("Done", StringComparison.Ordinal)).IsTrue();
        await Assert.That(savedArt.Contains("Replace key", StringComparison.Ordinal)).IsTrue();
        await Assert.That(savedArt.Contains("Remove key", StringComparison.Ordinal)).IsTrue();
        await Assert.That(savedArt.Contains("sk-secret", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task EmptyKey_OnEnter_StaysInEntry_WithInlineError()
    {
        var overlay = new ProviderAuthOverlay();
        overlay.Show([OpenRouter()]);

        _ = overlay.HandleKey(Enter());

        await Assert.That(overlay.StateMachine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(overlay.StateMachine.TakePendingSave()).IsNull();
        await Assert.That(overlay.StateMachine.ErrorMessage).Contains("empty");
        await Assert.That(Art(overlay)).Contains("API key cannot be empty");
    }

    [Test]
    public async Task Paste_StripsNewlinesAndControls_AndOnlyLandsInMaskedField()
    {
        var overlay = new ProviderAuthOverlay();
        var launcher = new RecordingLauncher();
        var copied = new List<string>();
        overlay.UrlLauncher = launcher;
        overlay.CopyRequested = copied.Add;
        overlay.Show([OpenRouter()]);

        _ = overlay.HandlePaste("  sk-o,c,q\nstill-here\r\n  ");

        await Assert.That(overlay.StateMachine.KeyLength).IsEqualTo("sk-o,c,qstill-here".Length);
        await Assert.That(copied).Count().IsEqualTo(0);
        await Assert.That(launcher.Urls).Count().IsEqualTo(0);
        await Assert.That(Art(overlay).Contains("sk-o,c,q", StringComparison.Ordinal)).IsFalse();

        _ = overlay.HandleKey(Enter());
        ProviderAuthSaveRequest? pending = overlay.StateMachine.TakePendingSave();
        await Assert.That(pending).IsNotNull();
        ProviderAuthSaveRequest request = pending!;
        await Assert.That(request.Key).IsEqualTo("sk-o,c,qstill-here");

        // Paste in Saved is swallowed and cannot mutate the saved fingerprint.
        var pasteAfterSave = new ProviderAuthOverlay();
        pasteAfterSave.Show([OpenRouter()]);
        Type(pasteAfterSave, "sk-first");
        _ = pasteAfterSave.HandleKey(Enter());
        ProviderAuthSaveRequest? first = pasteAfterSave.StateMachine.TakePendingSave();
        ProviderAuthSaveRequest firstRequest = first!;
        pasteAfterSave.StateMachine.CompleteSave(firstRequest.ProviderId, firstRequest.Key);
        _ = pasteAfterSave.HandlePaste("sk-second\n");
        await Assert.That(pasteAfterSave.StateMachine.TakePendingSave()).IsNull();
        await Assert.That(pasteAfterSave.StateMachine.State).IsEqualTo(ProviderAuthState.Saved);
    }

    [Test]
    public async Task FieldFocus_TreatsPrintableKeysAsText_NotShortcuts()
    {
        var overlay = new ProviderAuthOverlay();
        var launcher = new RecordingLauncher();
        var copied = new List<string>();
        overlay.UrlLauncher = launcher;
        overlay.CopyRequested = copied.Add;
        overlay.Show([OpenRouter()]);

        Type(overlay, "ocq");

        await Assert.That(overlay.StateMachine.KeyLength).IsEqualTo(3);
        await Assert.That(launcher.Urls).Count().IsEqualTo(0);
        await Assert.That(copied).Count().IsEqualTo(0);

        _ = overlay.HandleKey(new KeyEvent(KeyCode.Char, new Rune('o'), KeyModifiers.Ctrl, KeyEventType.Press, false));
        await Assert.That(launcher.Urls).Count().IsEqualTo(1);
        await Assert.That(launcher.Urls[0]).IsEqualTo("https://openrouter.ai/keys");

        _ = overlay.HandleKey(Tab());
        await Assert.That(overlay.FocusTarget).IsEqualTo(ProviderAuthFocusTarget.OpenKeyPage);
        _ = overlay.HandleKey(Enter());
        await Assert.That(launcher.Urls).Count().IsEqualTo(2);

        await Assert.That(overlay.FocusTarget).IsEqualTo(ProviderAuthFocusTarget.KeyField);
        _ = overlay.HandleKey(Tab());
        await Assert.That(overlay.FocusTarget).IsEqualTo(ProviderAuthFocusTarget.OpenKeyPage);
        _ = overlay.HandleKey(Tab(KeyModifiers.Shift));
        await Assert.That(overlay.FocusTarget).IsEqualTo(ProviderAuthFocusTarget.KeyField);

        _ = overlay.HandleKey(KeyEvent.Char(new Rune('\n')));
        await Assert.That(overlay.StateMachine.TakePendingSave()).IsNull();
        await Assert.That(overlay.StateMachine.State).IsEqualTo(ProviderAuthState.Entry);

        _ = overlay.HandleKey(Esc());
        await Assert.That(overlay.Visible).IsFalse();
    }

    [Test]
    public async Task BrowserLauncher_FailureShowsInlineHintAndKeepsFieldFocus()
    {
        var overlay = new ProviderAuthOverlay();
        var launcher = new RecordingLauncher { Next = Result.Failure("xdg-open is not installed") };
        overlay.UrlLauncher = launcher;
        overlay.Show([OpenRouter()]);

        _ = overlay.HandleKey(new KeyEvent(KeyCode.Char, new Rune('o'), KeyModifiers.Ctrl, KeyEventType.Press, false));

        await Assert.That(overlay.StateMachine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(overlay.FocusTarget).IsEqualTo(ProviderAuthFocusTarget.KeyField);
        await Assert.That(overlay.StateMachine.InlineNotice).Contains("Couldn't open browser");
        await Assert.That(overlay.StateMachine.InlineNotice).Contains("xdg-open is not installed");
        string art = Art(overlay);
        await Assert.That(art.Contains("Couldn't open browser", StringComparison.Ordinal)).IsTrue();
        await Assert.That(art.Contains("https://openrouter.ai/keys", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task KeyPageUrl_ResolvesExplicitThenSetupHint_AndRejectsNonWebSchemes()
    {
        ProviderAuthProvider explicitPage = OpenRouter(keyPage: "https://openrouter.ai/keys");
        ProviderAuthProvider fallback = new("groq", "Groq", "Fast", true,
            SetupHint: "Get a key at https://console.groq.com/keys and run it");
        ProviderAuthProvider invalid = new("bad", "Bad", "Bad", true,
            KeyPageUrl: "javascript:alert(1)",
            SetupHint: "Visit https://example.com/keys.");
        ProviderAuthProvider none = new("none", "None", "None", true);

        await Assert.That(explicitPage.ResolvedKeyPageUrl).IsEqualTo("https://openrouter.ai/keys");
        await Assert.That(fallback.ResolvedKeyPageUrl).IsEqualTo("https://console.groq.com/keys");
        await Assert.That(invalid.ResolvedKeyPageUrl).IsEqualTo("https://example.com/keys");
        await Assert.That(none.ResolvedKeyPageUrl).IsEqualTo(string.Empty);

        var overlay = new ProviderAuthOverlay();
        var launcher = new RecordingLauncher();
        overlay.UrlLauncher = launcher;
        overlay.Show([none]);
        _ = overlay.HandleKey(new KeyEvent(KeyCode.Char, new Rune('o'), KeyModifiers.Ctrl, KeyEventType.Press, false));
        await Assert.That(launcher.Urls).Count().IsEqualTo(0);
        await Assert.That(overlay.StateMachine.InlineNotice).Contains("No key page URL");
    }

    [Test]
    public async Task ErrorState_PreservesKeyAndFieldFocus_RetryCopyAndCancelWork()
    {
        var overlay = new ProviderAuthOverlay();
        var copied = new List<string>();
        overlay.CopyRequested = copied.Add;
        overlay.Show([OpenRouter()]);
        Type(overlay, "sk-bad");
        _ = overlay.HandleKey(Enter());
        ProviderAuthSaveRequest? first = overlay.StateMachine.TakePendingSave();
        await Assert.That(first).IsNotNull();

        overlay.StateMachine.FailSave("~/.harbor/config.json is read-only");

        await Assert.That(overlay.StateMachine.State).IsEqualTo(ProviderAuthState.Error);
        await Assert.That(overlay.FocusTarget).IsEqualTo(ProviderAuthFocusTarget.KeyField);
        await Assert.That(overlay.StateMachine.KeyLength).IsEqualTo("sk-bad".Length);
        await Assert.That(overlay.StateMachine.ErrorMessage).Contains("read-only");
        string errorArt = Art(overlay);
        await Assert.That(errorArt.Contains("Couldn't save key", StringComparison.Ordinal)).IsTrue();
        await Assert.That(errorArt.Contains("~/.harbor/config.json is read-only", StringComparison.Ordinal)).IsTrue();
        await Assert.That(errorArt.Contains("Retry save", StringComparison.Ordinal)).IsTrue();
        await Assert.That(errorArt.Contains("Copy error", StringComparison.Ordinal)).IsTrue();
        await Assert.That(errorArt.Contains("Cancel", StringComparison.Ordinal)).IsTrue();
        await Assert.That(errorArt.Contains("sk-bad", StringComparison.Ordinal)).IsFalse();

        _ = overlay.HandleKey(Enter());
        ProviderAuthSaveRequest? retry = overlay.StateMachine.TakePendingSave();
        await Assert.That(retry).IsNotNull();
        ProviderAuthSaveRequest retryRequest = retry!;
        await Assert.That(retryRequest.Key).IsEqualTo("sk-bad");
        overlay.StateMachine.FailSave("still read-only");

        _ = overlay.HandleKey(Tab()); // RetrySave
        _ = overlay.HandleKey(Tab()); // CopyError
        await Assert.That(overlay.FocusTarget).IsEqualTo(ProviderAuthFocusTarget.CopyError);
        _ = overlay.HandleKey(Enter());
        await Assert.That(copied).Contains("still read-only");
        await Assert.That(overlay.StateMachine.InlineNotice).Contains("copied");

        _ = overlay.HandleKey(Tab()); // Cancel
        await Assert.That(overlay.FocusTarget).IsEqualTo(ProviderAuthFocusTarget.Cancel);
        _ = overlay.HandleKey(Enter());
        await Assert.That(overlay.StateMachine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(overlay.Visible).IsTrue();
        await Assert.That(overlay.StateMachine.KeyLength).IsEqualTo("sk-bad".Length);
        await Assert.That(overlay.FocusTarget).IsEqualTo(ProviderAuthFocusTarget.KeyField);
        await Assert.That(overlay.StateMachine.ErrorMessage).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task MouseClick_ActionRow_CopiesUrlAndLaunchesBrowser()
    {
        var overlay = new ProviderAuthOverlay();
        var launcher = new RecordingLauncher();
        var copied = new List<string>();
        overlay.UrlLauncher = launcher;
        overlay.CopyRequested = copied.Add;
        overlay.Show([OpenRouter()]);

        string art = Art(overlay);
        (int col, int row) = FindText(art, "[ ↗ Open key page ]");
        _ = overlay.TryHandleMouse(col, row);
        await Assert.That(launcher.Urls).Count().IsEqualTo(1);
        await Assert.That(launcher.Urls[0]).IsEqualTo("https://openrouter.ai/keys");

        art = Art(overlay);
        (col, row) = FindText(art, "[ copy URL ]");
        _ = overlay.TryHandleMouse(col, row);
        await Assert.That(copied).Contains("https://openrouter.ai/keys");
        await Assert.That(overlay.StateMachine.InlineNotice).IsEqualTo("URL copied.");
    }

    [Test]
    public async Task Saved_ActionsMouse_ReplaceAndRemoveRequireConfirmation()
    {
        var overlay = new ProviderAuthOverlay();
        overlay.Show([OpenRouter()]);
        Type(overlay, "sk-first-1111");
        _ = overlay.HandleKey(Enter());
        ProviderAuthSaveRequest? first = overlay.StateMachine.TakePendingSave();
        ProviderAuthSaveRequest firstRequest = first!;
        overlay.StateMachine.CompleteSave(firstRequest.ProviderId, firstRequest.Key);

        string art = Art(overlay);
        (int col, int row) = FindText(art, "[ Replace key ]");
        _ = overlay.TryHandleMouse(col, row);
        await Assert.That(overlay.StateMachine.Confirmation).IsEqualTo(ProviderAuthConfirm.ReplaceKey);

        art = Art(overlay);
        (col, row) = FindText(art, "Confirm replace");
        _ = overlay.TryHandleMouse(col, row);
        await Assert.That(overlay.StateMachine.Confirmation).IsEqualTo(ProviderAuthConfirm.None);
        await Assert.That(overlay.StateMachine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(overlay.StateMachine.KeyLength).IsEqualTo(0);
        await Assert.That(overlay.FocusTarget).IsEqualTo(ProviderAuthFocusTarget.KeyField);

        Type(overlay, "sk-second-2222");
        _ = overlay.HandleKey(Enter());
        ProviderAuthSaveRequest? second = overlay.StateMachine.TakePendingSave();
        ProviderAuthSaveRequest secondRequest = second!;
        overlay.StateMachine.CompleteSave(secondRequest.ProviderId, secondRequest.Key);
        await Assert.That(overlay.StateMachine.Providers.Single(p => p.Id == "openrouter").Fingerprint)
            .IsEqualTo(new ProviderKeyFingerprint(14, "2222"));

        art = Art(overlay);
        (col, row) = FindText(art, "[ Remove key ]");
        _ = overlay.TryHandleMouse(col, row);
        await Assert.That(overlay.StateMachine.Confirmation).IsEqualTo(ProviderAuthConfirm.RemoveKey);

        art = Art(overlay);
        (col, row) = FindText(art, "[ Cancel ]");
        _ = overlay.TryHandleMouse(col, row);
        await Assert.That(overlay.StateMachine.Confirmation).IsEqualTo(ProviderAuthConfirm.None);
        await Assert.That(overlay.StateMachine.State).IsEqualTo(ProviderAuthState.Saved);

        art = Art(overlay);
        (col, row) = FindText(art, "[ Remove key ]");
        _ = overlay.TryHandleMouse(col, row);
        art = Art(overlay);
        (col, row) = FindText(art, "Confirm remove");
        _ = overlay.TryHandleMouse(col, row);
        await Assert.That(overlay.StateMachine.State).IsEqualTo(ProviderAuthState.Saving);
        ProviderAuthRemoveRequest? remove = overlay.StateMachine.TakePendingRemove();
        await Assert.That(remove).IsNotNull();
        ProviderAuthRemoveRequest removeRequest = remove!;
        await Assert.That(removeRequest.ProviderId).IsEqualTo("openrouter");
        overlay.StateMachine.CompleteRemove(removeRequest.ProviderId);
        await Assert.That(overlay.StateMachine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(overlay.StateMachine.Providers.Single(p => p.Id == "openrouter").Status)
            .IsEqualTo(ProviderAuthStatus.Key);
        await Assert.That(overlay.StateMachine.Providers.Single(p => p.Id == "openrouter").HasKey).IsFalse();
    }

    [Test]
    public async Task ProviderList_SearchFiltersStatusesAndLocalRowHasNoKeyField()
    {
        var all = new List<ProviderAuthProvider>
        {
            Kilocode(),
            OpenRouter(),
            new("groq", "Groq", "Fast inference", true, KeyPageUrl: "https://console.groq.com/keys"),
            new("off", "Offline", "Unavailable", true, IsAvailable: false),
            Ollama(),
        };
        var overlay = new ProviderAuthOverlay();
        overlay.Show(all);

        await Assert.That(overlay.StateMachine.FilteredProviders).Count().IsEqualTo(5);
        await Assert.That(overlay.StateMachine.Providers.Select(p => p.Status).ToArray()).IsEquivalentTo(new[]
        {
            ProviderAuthStatus.Key, ProviderAuthStatus.Key, ProviderAuthStatus.Key,
            ProviderAuthStatus.Off, ProviderAuthStatus.Local,
        });

        // Click the search line, type to filter, and confirm selection moves to first hit.
        (int col, int row) = FindText(Art(overlay), "Search providers");
        _ = overlay.TryHandleMouse(col, row);
        await Assert.That(overlay.FocusTarget).IsEqualTo(ProviderAuthFocusTarget.ProviderList);
        Type(overlay, "groq");
        await Assert.That(overlay.StateMachine.FilteredProviders).Count().IsEqualTo(1);
        await Assert.That(overlay.StateMachine.SelectedProviderId).IsEqualTo("groq");

        // Selecting the local provider shows its setup hint, no key field.
        _ = overlay.HandleKey(Esc());
        overlay.Show(all, "ollama");
        await Assert.That(overlay.StateMachine.Providers.Single(p => p.Id == "ollama").Status).IsEqualTo(ProviderAuthStatus.Local);
        string localArt = Art(overlay);
        await Assert.That(localArt.Contains("No API key required for this local provider.", StringComparison.Ordinal)).IsTrue();
        await Assert.That(localArt.Contains("Stored by AuthStore", StringComparison.Ordinal)).IsFalse();
        await Assert.That(localArt.Contains("Paste is captured", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task Layout_PromotesToFullPageBelow100Columns_AndFitsAt108()
    {
        var overlay = new ProviderAuthOverlay();
        overlay.Show([OpenRouter()]);

        Rect small = overlay.ComputeBox(new Rect(0, 0, 80, 24));
        await Assert.That(small).IsEqualTo(new Rect(0, 0, 80, 24));

        Rect normal = overlay.ComputeBox(new Rect(0, 0, 108, 34));
        await Assert.That(normal.Width).IsEqualTo(96);
        await Assert.That(normal.Height).IsLessThanOrEqualTo(30);

        string narrowArt = Art(overlay, 80, 24);
        await Assert.That(narrowArt.Contains("Open key page", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task Layer_IsModal_AndRoutesEscapeToTheOverlay()
    {
        var overlay = new ProviderAuthOverlay();
        overlay.Show([OpenRouter()]);
        var layer = new ProviderAuthOverlayLayer(overlay);
        layer.Sync(new Rect(0, 0, 100, 30));

        await Assert.That(layer.IsModal).IsTrue();
        await Assert.That(layer.Visible).IsTrue();
        await Assert.That(layer.OnKey(Esc())).IsTrue();
        await Assert.That(overlay.Visible).IsFalse();
    }
}

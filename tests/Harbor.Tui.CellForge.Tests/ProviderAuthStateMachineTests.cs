using System.Text;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Tests;

public sealed class ProviderAuthStateMachineTests
{
    private static ProviderAuthProvider Keyed(string id = "openrouter", bool hasKey = false) =>
        new(id, "OpenRouter", "Multi-provider router", true, hasKey,
            KeyPageUrl: "https://openrouter.ai/keys",
            Fingerprint: hasKey ? new ProviderKeyFingerprint(24, "4f2c") : null);

    private static ProviderAuthProvider Local(string id = "ollama") =>
        new(id, "Ollama (local)", "Local inference", false, KeyPageUrl: "https://ollama.ai");

    private static ProviderAuthProvider Unavailable(string id = "off") =>
        new(id, "Offline", "Unavailable", true, IsAvailable: false);

    private static (ProviderAuthStateMachine Machine, List<ProviderAuthFocusTarget> Focus) Create()
    {
        var focus = new List<ProviderAuthFocusTarget>();
        var machine = new ProviderAuthStateMachine(focus.Add);
        return (machine, focus);
    }

    [Test]
    public async Task Fingerprint_FromKey_TrimsAndKeepsLastFour()
    {
        await Assert.That(ProviderKeyFingerprint.FromKey("  sk-secret-4f2c  "))
            .IsEqualTo(new ProviderKeyFingerprint(14, "4f2c"));
        await Assert.That(ProviderKeyFingerprint.FromKey("abcd"))
            .IsEqualTo(new ProviderKeyFingerprint(4, "abcd"));
        await Assert.That(ProviderKeyFingerprint.FromKey(" ab "))
            .IsEqualTo(new ProviderKeyFingerprint(2, "ab"));
        await Assert.That(ProviderKeyFingerprint.FromKey("   "))
            .IsEqualTo(new ProviderKeyFingerprint(0, string.Empty));
        await Assert.That(ProviderKeyFingerprint.FromKey(null!))
            .IsEqualTo(new ProviderKeyFingerprint(0, string.Empty));
        await Assert.That(new ProviderKeyFingerprint(14, "4f2c").ToString())
            .IsEqualTo("length 14 · last4 4f2c");
    }

    [Test]
    public async Task KeyPageUrl_Resolve_PrefersExplicitWebUrlThenSetupHint()
    {
        await Assert.That(ProviderKeyPageUrl.Resolve("https://openrouter.ai/keys", "https://fallback.test"))
            .IsEqualTo("https://openrouter.ai/keys");
        await Assert.That(ProviderKeyPageUrl.Resolve("  http://example.test/keys  ", null))
            .IsEqualTo("http://example.test/keys");
        await Assert.That(ProviderKeyPageUrl.Resolve("javascript:alert(1)", "Get one at https://console.groq.com/keys and run it"))
            .IsEqualTo("https://console.groq.com/keys");
        await Assert.That(ProviderKeyPageUrl.Resolve(null, "Visit `https://example.com/keys`."))
            .IsEqualTo("https://example.com/keys");
        await Assert.That(ProviderKeyPageUrl.Resolve(null, "Visit (https://example.com/keys)."))
            .IsEqualTo("https://example.com/keys");
        await Assert.That(ProviderKeyPageUrl.Resolve("ftp://example.test", null))
            .IsNull();
        await Assert.That(ProviderKeyPageUrl.Resolve(null, "no url here"))
            .IsNull();
        await Assert.That(ProviderKeyPageUrl.Resolve(" ", " "))
            .IsNull();
    }

    [Test]
    public async Task ProviderRecord_StatusAndResolvedUrl_DeriveFromFlags()
    {
        await Assert.That(Keyed(hasKey: true).Status).IsEqualTo(ProviderAuthStatus.Ok);
        await Assert.That(Keyed().Status).IsEqualTo(ProviderAuthStatus.Key);
        await Assert.That(Unavailable().Status).IsEqualTo(ProviderAuthStatus.Off);
        await Assert.That(Local().Status).IsEqualTo(ProviderAuthStatus.Local);
        await Assert.That(Keyed().ResolvedKeyPageUrl).IsEqualTo("https://openrouter.ai/keys");
        await Assert.That(new ProviderAuthProvider("x", "X", "Desc", true).ResolvedKeyPageUrl)
            .IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Show_SelectsInitialProvider_FiltersAndReportsFocus()
    {
        var (machine, focus) = Create();
        var providers = new List<ProviderAuthProvider>
        {
            Keyed("kilocode"),
            Keyed("openrouter"),
            Keyed("saved", hasKey: true),
            Local(),
            Unavailable(),
        };

        machine.Show(providers, "openrouter");

        await Assert.That(machine.Providers).Count().IsEqualTo(5);
        await Assert.That(machine.FilteredProviders).Count().IsEqualTo(5);
        await Assert.That(machine.SelectedIndex).IsEqualTo(1);
        await Assert.That(machine.SelectedProviderId).IsEqualTo("openrouter");
        await Assert.That(machine.SelectedProvider?.Id).IsEqualTo("openrouter");
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(machine.KeyStorageNote)
            .IsEqualTo("~/.harbor/config.json → apiKeys.openrouter");
        await Assert.That(focus).IsEquivalentTo(new[] { ProviderAuthFocusTarget.KeyField });

        machine.Show(providers, "saved");
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(machine.SelectedProviderId).IsEqualTo("saved");
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.Done);

        machine.Show(providers, "ollama");
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(machine.SelectedProviderId).IsEqualTo("ollama");
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.OpenKeyPage);

        machine.Show(providers, "off");
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(machine.SelectedProviderId).IsEqualTo("off");
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.OpenKeyPage);

        machine.Show(providers, "missing");
        await Assert.That(machine.SelectedIndex).IsEqualTo(0);
        await Assert.That(machine.SelectedProviderId).IsEqualTo("kilocode");
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.KeyField);

        machine.Show([]);
        await Assert.That(machine.FilteredProviders).Count().IsEqualTo(0);
        await Assert.That(machine.SelectedIndex).IsEqualTo(-1);
        await Assert.That(machine.SelectedProviderId).IsEqualTo(string.Empty);
        await Assert.That(machine.SelectedProvider).IsNull();
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(machine.KeyStorageNote)
            .IsEqualTo("~/.harbor/config.json → apiKeys");
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.ProviderList);
        await Assert.That(() => machine.Show(null!)).Throws<ArgumentNullException>();
    }

    [Test]
    public async Task QueryFilter_MatchesIdDisplayDescription_AndSelectionFollows()
    {
        var (machine, focus) = Create();
        ProviderAuthProvider[] providers =
        [
            new ProviderAuthProvider("kilocode", "Kilocode", "Gateway", true),
            Keyed("openrouter"),
            new ProviderAuthProvider("groq", "Groq", "Fast inference", true),
            Local(),
            Unavailable(),
        ];
        machine.Show(providers);

        foreach (char c in "openr")
        {
            machine.AppendQueryChar(new Rune(c));
        }

        await Assert.That(machine.Query).IsEqualTo("openr");
        await Assert.That(machine.FilteredProviders.Select(static p => p.Id).ToArray())
            .IsEquivalentTo(new[] { "openrouter" });
        await Assert.That(machine.SelectedProviderId).IsEqualTo("openrouter");
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.ProviderList);

        machine.RemoveLastQueryChar();
        await Assert.That(machine.Query).IsEqualTo("open");
        await Assert.That(machine.FilteredProviders.Select(static p => p.Id).ToArray())
            .IsEquivalentTo(new[] { "openrouter" });

        foreach (char c in "zzz")
        {
            machine.AppendQueryChar(new Rune(c));
        }

        await Assert.That(machine.FilteredProviders).Count().IsEqualTo(0);
        await Assert.That(machine.SelectedIndex).IsEqualTo(-1);
        await Assert.That(machine.SelectedProviderId).IsEqualTo(string.Empty);
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.ProviderList);

        machine.Show(providers);
        foreach (char c in "fast")
        {
            machine.AppendQueryChar(new Rune(c));
        }

        await Assert.That(machine.FilteredProviders.Select(static p => p.Id).ToArray())
            .IsEquivalentTo(new[] { "groq" });
    }

    [Test]
    public async Task SelectionMovement_ClampsAndResetsPerProviderState()
    {
        var (machine, focus) = Create();
        machine.Show([Keyed("one"), Keyed("two", hasKey: true), Local(), Unavailable()]);
        machine.AppendKeyChar(new Rune('x'));

        machine.MoveSelection(1);
        await Assert.That(machine.SelectedProviderId).IsEqualTo("two");
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(machine.KeyLength).IsEqualTo(0);
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.ProviderList);

        machine.MoveSelection(1);
        await Assert.That(machine.SelectedProviderId).IsEqualTo("ollama");
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.ProviderList);

        machine.MoveSelection(1);
        await Assert.That(machine.SelectedProviderId).IsEqualTo("off");
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Entry);

        machine.MoveSelection(1);
        await Assert.That(machine.SelectedProviderId).IsEqualTo("off");

        machine.MoveSelection(int.MinValue);
        await Assert.That(machine.SelectedProviderId).IsEqualTo("one");
        await Assert.That(machine.SelectedIndex).IsEqualTo(0);

        machine.MoveSelection(int.MaxValue);
        await Assert.That(machine.SelectedProviderId).IsEqualTo("off");
        await Assert.That(machine.SelectedIndex).IsEqualTo(3);
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.ProviderList);
    }

    [Test]
    public async Task KeyEditing_PasteValidation_AndSanitize()
    {
        var (machine, focus) = Create();
        machine.Show([Keyed()]);

        await Assert.That(ProviderAuthStateMachine.SanitizeKeyPaste("  sk-o,c,q\nstill-here\r\n  "))
            .IsEqualTo("sk-o,c,qstill-here");
        await Assert.That(ProviderAuthStateMachine.SanitizeKeyPaste(" a\tb\u0001c "))
            .IsEqualTo("abc");
        await Assert.That(ProviderAuthStateMachine.SanitizeKeyPaste("   "))
            .IsEqualTo(string.Empty);
        await Assert.That(ProviderAuthStateMachine.SanitizeKeyPaste(string.Empty))
            .IsEqualTo(string.Empty);

        machine.PasteKey("  sk-o,c,q\nstill-here\r\n  ");
        await Assert.That(machine.KeyLength).IsEqualTo("sk-o,c,qstill-here".Length);
        await Assert.That(machine.KeyFieldMask).IsEqualTo(new string('•', machine.KeyLength));
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.KeyField);

        machine.AppendKeyChar(new Rune('!'));
        await Assert.That(machine.KeyLength).IsEqualTo("sk-o,c,qstill-here!".Length);
        machine.RemoveLastKeyChar();
        await Assert.That(machine.KeyLength).IsEqualTo("sk-o,c,qstill-here".Length);

        machine.AttemptSave();
        ProviderAuthSaveRequest? request = machine.TakePendingSave();
        await Assert.That(request).IsEqualTo(new ProviderAuthSaveRequest("openrouter", "sk-o,c,qstill-here"));
        await Assert.That(machine.TakePendingSave()).IsNull();

        machine.PasteKey("sk-second");
        await Assert.That(machine.KeyLength).IsEqualTo("sk-o,c,qstill-here".Length);
        machine.CompleteSave(request!.ProviderId, request.Key);
        machine.PasteKey("sk-second");
        await Assert.That(machine.KeyLength).IsEqualTo(0);
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Saved);
    }

    [Test]
    public async Task PasteKey_IgnoresUnavailableLocalAndEmptySanitizedText()
    {
        var (machine, focus) = Create();
        machine.Show([Local(), Unavailable()], "ollama");

        machine.PasteKey("sk-local");
        await Assert.That(machine.KeyLength).IsEqualTo(0);
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.OpenKeyPage);

        machine.PasteKey("   ");
        await Assert.That(machine.KeyLength).IsEqualTo(0);

        machine.Show([]);
        machine.PasteKey("sk-none");
        await Assert.That(machine.KeyLength).IsEqualTo(0);
    }

    [Test]
    public async Task AttemptSave_EmptyAndTrimmedTransitions()
    {
        var (machine, focus) = Create();
        machine.Show([Keyed()]);

        machine.AttemptSave();
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(machine.ErrorMessage).IsEqualTo("API key cannot be empty");
        await Assert.That(machine.TakePendingSave()).IsNull();
        await Assert.That(machine.KeyLength).IsEqualTo(0);
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.KeyField);

        machine.PasteKey("   ");
        machine.AppendKeyChar(new Rune(' '));
        machine.AttemptSave();
        await Assert.That(machine.ErrorMessage).IsEqualTo("API key cannot be empty");
        await Assert.That(machine.KeyLength).IsEqualTo(1);

        machine.Show([Keyed()]);
        machine.PasteKey("  sk-trim-me  ");
        machine.AttemptSave();
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Saving);
        await Assert.That(machine.ErrorMessage).IsEqualTo(string.Empty);
        await Assert.That(machine.InlineNotice).IsEqualTo(string.Empty);
        await Assert.That(machine.TakePendingSave())
            .IsEqualTo(new ProviderAuthSaveRequest("openrouter", "sk-trim-me"));
        await Assert.That(machine.KeyLength).IsEqualTo("sk-trim-me".Length);
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.KeyField);

        machine.AttemptSave();
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Saving);
        await Assert.That(machine.TakePendingSave())
            .IsEqualTo(new ProviderAuthSaveRequest("openrouter", "sk-trim-me"));
    }

    [Test]
    public async Task CompleteAndFailSave_UpdateProviderAndFocus()
    {
        var (machine, focus) = Create();
        machine.Show([Keyed("openrouter"), Keyed("kilocode")], "openrouter");
        machine.PasteKey("sk-bad");
        machine.AttemptSave();
        _ = machine.TakePendingSave();

        machine.FailSave("~/.harbor/config.json is read-only");
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Error);
        await Assert.That(machine.ErrorMessage).IsEqualTo("~/.harbor/config.json is read-only");
        await Assert.That(machine.KeyLength).IsEqualTo("sk-bad".Length);
        await Assert.That(machine.IsKeyEntryState).IsTrue();
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.KeyField);

        machine.FailSave(" ");
        await Assert.That(machine.ErrorMessage).IsEqualTo("Could not save API key");

        machine.SetNotice("URL copied.");
        machine.AppendKeyChar(new Rune('!'));
        await Assert.That(machine.InlineNotice).IsEqualTo(string.Empty);
        await Assert.That(machine.ErrorMessage).IsEqualTo(string.Empty);

        machine.CompleteSave("kilocode", "sk-other");
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Error);
        await Assert.That(machine.SelectedProviderId).IsEqualTo("openrouter");
        await Assert.That(machine.Providers.Single(static p => p.Id == "kilocode").HasKey).IsTrue();
        await Assert.That(machine.Providers.Single(static p => p.Id == "kilocode").Fingerprint)
            .IsEqualTo(ProviderKeyFingerprint.FromKey("sk-other"));

        machine.CompleteSave("openrouter", "sk-secret-4f2c");
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(machine.Confirmation).IsEqualTo(ProviderAuthConfirm.None);
        await Assert.That(machine.KeyLength).IsEqualTo(0);
        await Assert.That(machine.ErrorMessage).IsEqualTo(string.Empty);
        await Assert.That(machine.InlineNotice).IsEqualTo(string.Empty);
        await Assert.That(machine.Providers.Single(static p => p.Id == "openrouter").Status)
            .IsEqualTo(ProviderAuthStatus.Ok);
        await Assert.That(machine.Providers.Single(static p => p.Id == "openrouter").Fingerprint)
            .IsEqualTo(new ProviderKeyFingerprint(14, "4f2c"));
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.Done);

        machine.SetLiveCheck("openrouter", "ok · 3 model(s) reachable (12 ms)");
        await Assert.That(machine.SelectedProvider?.LiveCheck)
            .IsEqualTo("ok · 3 model(s) reachable (12 ms)");
    }

    [Test]
    public async Task ErrorCancel_AndRetry_KeepKeyAndClearTransientState()
    {
        var (machine, focus) = Create();
        machine.Show([Keyed()]);
        machine.PasteKey("sk-bad");
        machine.AttemptSave();
        _ = machine.TakePendingSave();
        machine.FailSave("still read-only");

        machine.CancelError();
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(machine.ErrorMessage).IsEqualTo(string.Empty);
        await Assert.That(machine.InlineNotice).IsEqualTo(string.Empty);
        await Assert.That(machine.KeyLength).IsEqualTo("sk-bad".Length);
        await Assert.That(machine.IsKeyEntryState).IsTrue();
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.KeyField);

        machine.AttemptSave();
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Saving);
        await Assert.That(machine.TakePendingSave())
            .IsEqualTo(new ProviderAuthSaveRequest("openrouter", "sk-bad"));
    }

    [Test]
    public async Task ConfirmReplace_ApplyAndCancel()
    {
        var (machine, focus) = Create();
        machine.Show([Keyed(hasKey: true)]);

        machine.BeginConfirmReplace();
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(machine.Confirmation).IsEqualTo(ProviderAuthConfirm.ReplaceKey);
        await Assert.That(machine.InlineNotice).IsEqualTo(string.Empty);
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.ConfirmReplace);

        machine.CancelConfirmation();
        await Assert.That(machine.Confirmation).IsEqualTo(ProviderAuthConfirm.None);
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.Done);

        machine.BeginConfirmReplace();
        machine.SetNotice("copied");
        machine.BeginConfirmReplace();
        await Assert.That(machine.InlineNotice).IsEqualTo(string.Empty);
        machine.ApplyConfirmReplace();
        await Assert.That(machine.Confirmation).IsEqualTo(ProviderAuthConfirm.None);
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(machine.KeyLength).IsEqualTo(0);
        await Assert.That(machine.ErrorMessage).IsEqualTo(string.Empty);
        await Assert.That(machine.InlineNotice).IsEqualTo(string.Empty);
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.KeyField);
    }

    [Test]
    public async Task ConfirmRemove_PendingRequestAndCompletion()
    {
        var (machine, focus) = Create();
        machine.Show([Keyed(hasKey: true)]);

        machine.BeginConfirmRemove();
        await Assert.That(machine.Confirmation).IsEqualTo(ProviderAuthConfirm.RemoveKey);
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.ConfirmRemove);

        int focusCount = focus.Count;
        machine.ApplyConfirmRemove();
        await Assert.That(machine.Confirmation).IsEqualTo(ProviderAuthConfirm.None);
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Saving);
        await Assert.That(machine.IsRemovingKey).IsTrue();
        await Assert.That(machine.ErrorMessage).IsEqualTo(string.Empty);
        await Assert.That(machine.InlineNotice).IsEqualTo(string.Empty);
        await Assert.That(focus).Count().IsEqualTo(focusCount);
        ProviderAuthRemoveRequest? remove = machine.TakePendingRemove();
        await Assert.That(remove).IsEqualTo(new ProviderAuthRemoveRequest("openrouter"));
        await Assert.That(machine.TakePendingRemove()).IsNull();

        machine.CompleteRemove("openrouter");
        await Assert.That(machine.IsRemovingKey).IsFalse();
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(machine.Confirmation).IsEqualTo(ProviderAuthConfirm.None);
        await Assert.That(machine.KeyLength).IsEqualTo(0);
        await Assert.That(machine.ErrorMessage).IsEqualTo(string.Empty);
        await Assert.That(machine.InlineNotice).IsEqualTo("Key removed.");
        await Assert.That(machine.SelectedProvider?.HasKey).IsFalse();
        await Assert.That(machine.SelectedProvider?.Fingerprint).IsNull();
        await Assert.That(machine.SelectedProvider?.LiveCheck).IsEqualTo(string.Empty);
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.KeyField);
    }

    [Test]
    public async Task FailRemove_RetrySaveOrRemove_EmitsRemoveRequestWithoutSave()
    {
        var (machine, focus) = Create();
        machine.Show([Keyed(hasKey: true)]);
        machine.BeginConfirmRemove();
        machine.ApplyConfirmRemove();
        _ = machine.TakePendingRemove();

        machine.FailRemove("openrouter", " ");
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Error);
        await Assert.That(machine.ErrorMessage).IsEqualTo("Could not remove API key");
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.KeyField);

        machine.FailRemove("openrouter", "disk is full");
        await Assert.That(machine.ErrorMessage).IsEqualTo("disk is full");

        machine.RetrySaveOrRemove();
        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Saving);
        await Assert.That(machine.IsRemovingKey).IsTrue();
        await Assert.That(machine.TakePendingSave()).IsNull();
        await Assert.That(machine.TakePendingRemove())
            .IsEqualTo(new ProviderAuthRemoveRequest("openrouter"));
        await Assert.That(machine.IsRemovingKey).IsFalse();
    }

    [Test]
    public async Task RemoveForAnotherProvider_LeavesSelectionStateUntouched()
    {
        var (machine, focus) = Create();
        machine.Show([Keyed("openrouter", hasKey: true), Keyed("kilocode", hasKey: true)], "openrouter");
        int focusCount = focus.Count;

        machine.CompleteRemove("kilocode");

        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(machine.SelectedProviderId).IsEqualTo("openrouter");
        await Assert.That(machine.SelectedProvider?.HasKey).IsTrue();
        await Assert.That(machine.InlineNotice).IsEqualTo(string.Empty);
        await Assert.That(machine.Providers.Single(static p => p.Id == "kilocode").HasKey).IsFalse();
        await Assert.That(focus).Count().IsEqualTo(focusCount);
    }

    [Test]
    public async Task Hide_ResetsAllStateAndRequestsKeyFieldFocus()
    {
        var (machine, focus) = Create();
        machine.Show([Keyed()]);
        machine.PasteKey("sk-x");
        machine.AttemptSave();

        machine.Hide();

        await Assert.That(machine.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(machine.Providers).Count().IsEqualTo(0);
        await Assert.That(machine.FilteredProviders).Count().IsEqualTo(0);
        await Assert.That(machine.FilteredCount).IsEqualTo(0);
        await Assert.That(machine.Query).IsEqualTo(string.Empty);
        await Assert.That(machine.SelectedIndex).IsEqualTo(-1);
        await Assert.That(machine.SelectedProviderId).IsEqualTo(string.Empty);
        await Assert.That(machine.KeyLength).IsEqualTo(0);
        await Assert.That(machine.ErrorMessage).IsEqualTo(string.Empty);
        await Assert.That(machine.InlineNotice).IsEqualTo(string.Empty);
        await Assert.That(machine.Confirmation).IsEqualTo(ProviderAuthConfirm.None);
        await Assert.That(machine.IsRemovingKey).IsFalse();
        await Assert.That(machine.TakePendingSave()).IsNull();
        await Assert.That(machine.TakePendingRemove()).IsNull();
        await Assert.That(focus[^1]).IsEqualTo(ProviderAuthFocusTarget.KeyField);
    }
}

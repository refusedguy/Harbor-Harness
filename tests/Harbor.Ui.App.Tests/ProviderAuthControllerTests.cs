using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Ipc;
using Harbor.Ui.App.Auth;
using Harbor.Ui.App.Onboarding;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Rendering.Input;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     ADR-088 S5: provider auth and onboarding state live in Harbor.Ui.App with
///     masked state only, a host-owned secret buffer, settings-client effects and
///     sentinel assertions across state/ToString/artifacts.
/// </summary>
public sealed class ProviderAuthControllerTests
{
    private const string Sentinel = "sk-SENTINEL-DO-NOT-LEAK";

    private sealed class RecordingSettingsClient : IHarborSettingsClient
    {
        public AuthStatusSnapshot Statuses { get; set; } = new([]);
        public List<(string ProviderId, string Key)> Saved { get; } = [];
        public List<string> Removed { get; } = [];
        public List<string> Tested { get; } = [];
        public List<HarborSettingsPatch> Patches { get; } = [];
        public bool FailWrites { get; set; }
        public string WriteError { get; set; } = "~/.harbor/config.json is read-only";

        public Task<Result<AuthStatusSnapshot>> GetAuthStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success(Statuses));

        public Task<Result<ProviderAuthStatusInfo>> SetProviderApiKeyAsync(
            string providerId, string apiKey, CancellationToken ct = default)
        {
            if (FailWrites)
            {
                return Task.FromResult(Result.Failure<ProviderAuthStatusInfo>(WriteError));
            }

            Saved.Add((providerId, apiKey));
            return Task.FromResult(Result.Success(new ProviderAuthStatusInfo(
                providerId, true, "sk-...masked", apiKey.Length, "config")));
        }

        public Task<Result<ProviderAuthStatusInfo>> ClearProviderApiKeyAsync(
            string providerId, CancellationToken ct = default)
        {
            if (FailWrites)
            {
                return Task.FromResult(Result.Failure<ProviderAuthStatusInfo>(WriteError));
            }

            Removed.Add(providerId);
            return Task.FromResult(Result.Success(new ProviderAuthStatusInfo(providerId, false)));
        }

        public Task<Result<ProviderTestResult>> TestProviderAsync(
            string providerId, CancellationToken ct = default)
        {
            Tested.Add(providerId);
            return Task.FromResult(Result.Success(new ProviderTestResult(providerId, true, "reachable", 12)));
        }

        public Task<Result<HarborSettings>> UpdateSettingsAsync(
            HarborSettingsPatch patch, CancellationToken ct = default)
        {
            if (FailWrites)
            {
                return Task.FromResult(Result.Failure<HarborSettings>(WriteError));
            }

            Patches.Add(patch);
            return Task.FromResult(Result.Success(new HarborSettings(
                patch.DefaultProvider ?? string.Empty,
                patch.DefaultModel ?? string.Empty,
                patch.DefaultAgent ?? string.Empty,
                patch.OnboardingCompleted ?? false,
                "jsonl")));
        }
    }

    private static ProviderAuthProvider Keyed(string id = "openrouter", bool hasKey = false) =>
        new(id, "OpenRouter", "Multi-provider router", true, hasKey,
            KeyPageUrl: "https://openrouter.ai/keys",
            Fingerprint: hasKey ? new ProviderKeyFingerprint(24, "4f2c") : null);

    private static ProviderAuthProvider Local(string id = "ollama") =>
        new(id, "Ollama (local)", "Local inference", false, KeyPageUrl: "https://ollama.ai");

    [Test]
    public async Task SecretBuffer_SanitizesPastes_AndNeverExposesRawText()
    {
        await Assert.That(ProviderAuthReducer.SanitizePaste("  sk-o,c,q\nstill-here\r\n  "))
            .IsEqualTo("sk-o,c,qstill-here");
        await Assert.That(ProviderAuthReducer.SanitizePaste(" a\tb\u0001c ")).IsEqualTo("abc");
        await Assert.That(ProviderAuthReducer.SanitizePaste("   ")).IsEqualTo(string.Empty);

        var buffer = new ProviderAuthSecretBuffer();
        await Assert.That(buffer.AppendSanitized("  sk-o,c,q\nstill-here\r\n  ")).IsEqualTo("sk-o,c,qstill-here".Length);
        await Assert.That(buffer.Length).IsEqualTo("sk-o,c,qstill-here".Length);
        await Assert.That(buffer.Mask).IsEqualTo(new string('•', buffer.Length));
        await Assert.That(buffer.Mask.Contains("sk-", StringComparison.Ordinal)).IsFalse();
        await Assert.That(buffer.ToString()!.Contains("sk-", StringComparison.Ordinal)).IsFalse();
        await Assert.That(buffer.RemoveLast()).IsTrue();
        await Assert.That(buffer.Length).IsEqualTo("sk-o,c,qstill-here".Length - 1);
        buffer.Clear();
        await Assert.That(buffer.IsEmpty).IsTrue();
        await Assert.That(buffer.RemoveLast()).IsFalse();
    }

    [Test]
    public async Task Reducer_ShowSelectQueryConfirmErrorAndHide_KeepMaskedInvariants()
    {
        var store = HarborAppReducer.CreateStore();
        var controller = new ProviderAuthController(store);
        ProviderAuthProvider[] providers = [Keyed("kilocode"), Keyed("openrouter"), Keyed("saved", hasKey: true), Local(), new("off", "Offline", "Unavailable", true, IsAvailable: false)];

        controller.Show(providers, "openrouter");
        await Assert.That(controller.Visible).IsTrue();
        await Assert.That(controller.State.FilteredCount).IsEqualTo(5);
        await Assert.That(controller.State.SelectedIndex).IsEqualTo(1);
        await Assert.That(controller.State.SelectedProviderId).IsEqualTo("openrouter");
        await Assert.That(controller.State.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(controller.State.Focus).IsEqualTo(ProviderAuthFocusTarget.KeyField);
        await Assert.That(controller.State.KeyStorageNote).IsEqualTo("~/.harbor/config.json → apiKeys.openrouter");

        controller.Show(providers, "saved");
        await Assert.That(controller.State.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(controller.State.Focus).IsEqualTo(ProviderAuthFocusTarget.Done);

        controller.Show(providers, "ollama");
        await Assert.That(controller.State.SelectedProviderId).IsEqualTo("ollama");
        await Assert.That(controller.State.Focus).IsEqualTo(ProviderAuthFocusTarget.OpenKeyPage);

        ProviderAuthProvider[] queryProviders =
        [
            new ProviderAuthProvider("kilocode", "Kilocode", "Gateway", true),
            Keyed("openrouter"),
            new ProviderAuthProvider("groq", "Groq", "Fast inference", true),
            new ProviderAuthProvider("saved", "Saved", "Configured provider", true, hasKey: true),
            Local(),
        ];
        controller.Show(queryProviders);
        foreach (char c in "openr")
        {
            controller.AppendQueryChar(new Rune(c));
        }
        await Assert.That(controller.State.Query).IsEqualTo("openr");
        await Assert.That(controller.State.FilteredProviders.Select(static p => p.Id).ToArray())
            .IsEquivalentTo(new[] { "openrouter" });
        controller.RemoveLastQueryChar();
        await Assert.That(controller.State.Query).IsEqualTo("open");

        controller.Show([Keyed("one"), Keyed("two", hasKey: true), Local(), new("off", "Offline", "Unavailable", true, IsAvailable: false)]);
        controller.AppendKeyChar(new Rune('x'));
        controller.MoveSelection(1);
        await Assert.That(controller.State.SelectedProviderId).IsEqualTo("two");
        await Assert.That(controller.State.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(controller.State.KeyLength).IsEqualTo(0);
        await Assert.That(controller.Buffer.IsEmpty).IsTrue();
        controller.MoveSelection(int.MaxValue);
        await Assert.That(controller.State.SelectedProviderId).IsEqualTo("off");

        controller.Show([Keyed(hasKey: true)]);
        controller.BeginConfirmReplace();
        await Assert.That(controller.State.Confirmation).IsEqualTo(ProviderAuthConfirm.ReplaceKey);
        await Assert.That(controller.State.Focus).IsEqualTo(ProviderAuthFocusTarget.ConfirmReplace);
        controller.CancelConfirmation();
        await Assert.That(controller.State.State).IsEqualTo(ProviderAuthState.Saved);
        controller.BeginConfirmRemove();
        await Assert.That(controller.State.Confirmation).IsEqualTo(ProviderAuthConfirm.RemoveKey);
        controller.ApplyConfirmRemove();
        await Assert.That(controller.State.IsRemovingKey).IsTrue();
        await Assert.That(controller.State.PendingRemoveProviderId).IsEqualTo("openrouter");
        controller.FailRemove("openrouter", " ");
        await Assert.That(controller.State.ErrorMessage).IsEqualTo("Could not remove API key");
        controller.CancelError();
        await Assert.That(controller.State.State).IsEqualTo(ProviderAuthState.Entry);

        controller.PasteKey("sk-x");
        controller.AttemptSave();
        await Assert.That(controller.State.State).IsEqualTo(ProviderAuthState.Saving);
        controller.Hide();
        await Assert.That(controller.Visible).IsFalse();
        await Assert.That(controller.Buffer.IsEmpty).IsTrue();
        await Assert.That(controller.State.Providers.Length).IsEqualTo(0);
        await Assert.That(controller.State.PendingSaveProviderId).IsNull();
    }

    [Test]
    public async Task OpenAsync_UsesMaskedStatuses_AndSaveRemoveTestEffectsGoThroughSettingsClient()
    {
        var settings = new RecordingSettingsClient
        {
            Statuses = new AuthStatusSnapshot(
            [
                new ProviderAuthStatusInfo("openrouter", true, "abc...4f2c", 14, "config"),
            ]),
        };
        var store = HarborAppReducer.CreateStore();
        var controller = ProviderAuthController.Create(store, settings);
        ProviderAuthPreset[] presets =
        [
            new("openrouter", "OpenRouter", "Router", true, "https://openrouter.ai/keys"),
            new("kilocode", "Kilocode", "Gateway", true, "https://kilocode.ai"),
        ];

        await controller.OpenAsync(presets, "openrouter", CancellationToken.None);
        await Assert.That(controller.State.SelectedProviderId).IsEqualTo("openrouter");
        await Assert.That(controller.State.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(controller.State.SelectedProvider!.Fingerprint)
            .IsEqualTo(new ProviderKeyFingerprint(14, "4f2c"));
        controller.Show(controller.State.Providers, "kilocode");

        controller.PasteKey("  sk-trim-me  ");
        controller.AttemptSave();
        await Assert.That(controller.State.PendingSaveProviderId).IsEqualTo("kilocode");
        await controller.DrainPendingAsync(CancellationToken.None);

        await Assert.That(settings.Saved).IsEquivalentTo(new[] { ("kilocode", "sk-trim-me") });
        await Assert.That(controller.State.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(controller.State.KeyLength).IsEqualTo(0);
        await Assert.That(controller.Buffer.IsEmpty).IsTrue();
        await Assert.That(controller.State.SelectedProvider!.Fingerprint)
            .IsEqualTo(ProviderKeyFingerprint.FromKey("sk-trim-me"));
        await Assert.That(settings.Tested).IsEquivalentTo(new[] { "kilocode" });
        await Assert.That(controller.State.SelectedProvider!.LiveCheck).StartsWith("checking");
        controller.DrainPendingUpdates();
        await Assert.That(controller.State.SelectedProvider!.LiveCheck).Contains("reachable");

        controller.BeginConfirmRemove();
        controller.ApplyConfirmRemove();
        await controller.DrainPendingAsync(CancellationToken.None);
        await Assert.That(settings.Removed).IsEquivalentTo(new[] { "kilocode" });
        await Assert.That(controller.State.State).IsEqualTo(ProviderAuthState.Entry);
        await Assert.That(controller.State.InlineNotice).IsEqualTo("Key removed.");
    }

    [Test]
    public async Task SaveFailure_KeepsKeyInHostBufferAndRetries()
    {
        var settings = new RecordingSettingsClient { FailWrites = true };
        var store = HarborAppReducer.CreateStore();
        var controller = ProviderAuthController.Create(store, settings);
        controller.Show([Keyed("openrouter")]);

        controller.PasteKey("sk-retry-key");
        controller.AttemptSave();
        await controller.DrainPendingAsync(CancellationToken.None);
        await Assert.That(controller.State.State).IsEqualTo(ProviderAuthState.Error);
        await Assert.That(controller.State.ErrorMessage).Contains("read-only");
        await Assert.That(controller.State.KeyLength).IsEqualTo("sk-retry-key".Length);
        await Assert.That(controller.Buffer.Length).IsEqualTo("sk-retry-key".Length);
        await Assert.That(controller.Buffer.Fingerprint()).IsEqualTo(ProviderKeyFingerprint.FromKey("sk-retry-key"));

        settings.FailWrites = false;
        controller.RetrySaveOrRemove();
        await controller.DrainPendingAsync(CancellationToken.None);
        await Assert.That(controller.State.State).IsEqualTo(ProviderAuthState.Saved);
        await Assert.That(settings.Saved.Single()).IsEqualTo(("openrouter", "sk-retry-key"));
        await Assert.That(controller.Buffer.IsEmpty).IsTrue();
    }

    [Test]
    public async Task Sentinel_NeverLeaksIntoStateMessagesToStringOrArtifacts()
    {
        var settings = new RecordingSettingsClient();
        var store = HarborAppReducer.CreateStore();
        var controller = ProviderAuthController.Create(store, settings);
        controller.Show([Keyed("openrouter")]);
        controller.PasteKey(Sentinel);
        var artifacts = new List<(string Artifact, string Text)>
        {
            ("state-toString", store.State.ToString()),
            ("auth-state-toString", controller.State.ToString()),
            ("created-messages", string.Join('\n', new HarborAppMsg[]
            {
                new HarborAppMsg.ProviderAuth(new ProviderAuthMsg.Show([Keyed("openrouter")])),
                new HarborAppMsg.ProviderAuth(new ProviderAuthMsg.KeyLengthChanged(Sentinel.Length)),
                new HarborAppMsg.ProviderAuth(new ProviderAuthMsg.AttemptSave(Sentinel.Length)),
            })),
            ("buffer-mask", controller.Buffer.Mask),
        };
        controller.AttemptSave();
        await controller.DrainPendingAsync(CancellationToken.None);
        artifacts.Add(("post-save-state", store.State.ToString()));
        artifacts.Add(("post-save-buffer", controller.Buffer.Mask));

        IReadOnlyList<string> leaks = artifacts
            .Where(a => a.Text.Contains(Sentinel, StringComparison.Ordinal))
            .Select(a => a.Artifact)
            .ToList();
        await Assert.That(leaks).IsEmpty()
            .Because("raw keys must never enter state, messages, ToString or masked artifacts: " + string.Join(", ", leaks));
        await Assert.That(settings.Saved.Single().Key).IsEqualTo(Sentinel);
        await Assert.That(store.State.ToString().Contains("••", StringComparison.Ordinal)
            || controller.State.KeyLength == 0).IsTrue();
    }

    [Test]
    public async Task Onboarding_FlowCapturesKeyInBuffer_AndPersistsThroughSettingsClient()
    {
        var settings = new RecordingSettingsClient();
        var store = HarborAppReducer.CreateStore();
        var controller = OnboardingController.Create(store, settings);
        OnboardingProvider kilo = new("kilocode", "Kilo", "tencent/hy3:free", true, "Get a key at https://kilo.ai");
        OnboardingAgent code = new("code", "Code");
        controller.Start([kilo], null, null, [code]);

        await Assert.That(controller.Step).IsEqualTo(OnboardingStep.Welcome);
        await Assert.That(controller.Dialog.Kind).IsEqualTo(OnboardingDialogKind.Alert);
        controller.HandleKey(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false));
        await Assert.That(controller.Step).IsEqualTo(OnboardingStep.Provider);
        controller.HandleKey(new ConsoleKeyInfo('1', ConsoleKey.D1, false, false, false));
        controller.HandleKey(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false));
        await Assert.That(controller.Step).IsEqualTo(OnboardingStep.Auth);

        foreach (char c in Sentinel)
        {
            controller.HandleKey(new ConsoleKeyInfo(c, ConsoleKey.A, false, false, false));
        }
        await Assert.That(controller.State.KeyLength).IsEqualTo(Sentinel.Length);
        await Assert.That(controller.State.Dialog.Input).IsEqualTo(string.Empty);
        await Assert.That(controller.State.ToString().Contains(Sentinel, StringComparison.Ordinal)).IsFalse();

        controller.HandleKey(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false));
        await Assert.That(controller.Step).IsEqualTo(OnboardingStep.Model);
        await Assert.That(controller.Dialog.Input).IsEqualTo("tencent/hy3:free");
        controller.HandleKey(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false));
        controller.HandleKey(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false));
        controller.HandleKey(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false));
        await Assert.That(controller.IsComplete).IsTrue();
        await Assert.That(controller.Result.Value.Completed).IsTrue();
        await Assert.That(controller.Result.Value.ProviderId).IsEqualTo("kilocode");
        await Assert.That(controller.Result.Value.Model).IsEqualTo("kilocode/tencent/hy3:free");

        string line = await controller.FinishAsync(CancellationToken.None);
        await Assert.That(line).IsEqualTo("Setup complete: kilocode / kilocode/tencent/hy3:free / code.");
        await Assert.That(settings.Saved).IsEquivalentTo(new[] { ("kilocode", Sentinel) });
        await Assert.That(settings.Patches.Single()).IsEqualTo(new HarborSettingsPatch(
            DefaultProvider: "kilocode",
            DefaultModel: "kilocode/tencent/hy3:free",
            DefaultAgent: "code",
            OnboardingCompleted: true));
        await Assert.That(controller.Buffer.IsEmpty).IsTrue();
        await Assert.That(store.State.ToString().Contains(Sentinel, StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task Onboarding_CancelFromAuth_ClearsBuffer_AndRequestsApplyNothing()
    {
        var store = HarborAppReducer.CreateStore();
        var controller = new OnboardingController(store);
        controller.Start(
            [new OnboardingProvider("kilocode", "Kilo", "m", true, "https://kilo.ai")],
            null,
            null,
            [new OnboardingAgent("code", "Code")]);
        controller.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        controller.HandleKey(KeyEvent.Char(new Rune('1')));
        controller.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        controller.HandleKey(KeyEvent.Char(new Rune('k')));
        await Assert.That(controller.State.KeyLength).IsEqualTo(1);

        var release = new KeyEvent(KeyCode.Char, new Rune('x'), KeyModifiers.None, KeyEventType.Release, isKittyEncoded: true);
        await Assert.That(controller.HandleKey(release)).IsFalse();
        await Assert.That(controller.State.KeyLength).IsEqualTo(1);

        await Assert.That(controller.HandleKey(KeyEvent.Simple(KeyCode.Escape))).IsTrue();
        await Assert.That(controller.IsComplete).IsTrue();
        await Assert.That(controller.Result.Value.Completed).IsFalse();
        await Assert.That(controller.Buffer.IsEmpty).IsTrue();
        await Assert.That(controller.HandleKey(KeyEvent.Simple(KeyCode.Enter))).IsFalse();
    }

    [Test]
    public async Task FingerprintFromMasked_OnlyUsesFourCharTail()
    {
        await Assert.That(ProviderKeyFingerprint.FromMasked(14, "abc...4f2c"))
            .IsEqualTo(new ProviderKeyFingerprint(14, "4f2c"));
        await Assert.That(ProviderKeyFingerprint.FromMasked(8, "sk...q")).IsNull();
        await Assert.That(ProviderKeyFingerprint.FromMasked(0, null)).IsNull();
        await Assert.That(ProviderKeyFingerprint.FromKey("  sk-secret-4f2c  "))
            .IsEqualTo(new ProviderKeyFingerprint(14, "4f2c"));
    }
}

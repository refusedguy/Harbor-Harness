using System.Text;
using System.Collections.Immutable;
using CSharpFunctionalExtensions;
using Harbor.Ipc;
using Harbor.Ui.App.Auth;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Rendering.Input;

namespace Harbor.Ui.App.Onboarding;

/// <summary>
///     Renderer-neutral onboarding controller (ADR-088 S5). Owns the wizard state
///     machine, the host secret buffer for the API-key step and persistence of the
///     completed outcome through <see cref="IHarborSettingsClient" />. Renderers
///     paint <see cref="OnboardingUiState.Dialog" /> and forward keys only.
/// </summary>
public sealed class OnboardingController
{
    private readonly HarborUiStore _store;
    private readonly IHarborSettingsClient? _settings;
    private readonly ProviderAuthSecretBuffer _buffer;

    public OnboardingController(
        HarborUiStore store,
        ProviderAuthSecretBuffer? buffer = null)
        : this(store, settings: null, buffer)
    {
    }

    private OnboardingController(
        HarborUiStore store,
        object? settings,
        ProviderAuthSecretBuffer? buffer)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _settings = settings as IHarborSettingsClient;
        if (settings is not null && _settings is null)
        {
            throw new ArgumentException("settings must implement IHarborSettingsClient", nameof(settings));
        }

        _buffer = buffer ?? new ProviderAuthSecretBuffer();
    }

    /// <summary>Create a controller wired to the daemon-owned settings/auth client.</summary>
    public static OnboardingController Create(
        HarborUiStore store,
        IHarborSettingsClient? settings,
        ProviderAuthSecretBuffer? buffer = null) => new(store, settings, buffer);

    public OnboardingUiState State => _store.State.Onboarding;

    public OnboardingStep Step => State.Step;

    public OnboardingDialogState Dialog => State.Dialog;

    public bool IsComplete => State.IsComplete;

    public bool Active => State.IsActive;

    public Maybe<OnboardingResult> Result => State.Result;

    public Maybe<OnboardingProvider> SelectedProvider => Maybe.From(State.SelectedProvider);

    public ProviderAuthSecretBuffer Buffer => _buffer;

    /// <summary>Start the flow from the host-supplied catalogues; ignored unless idle.</summary>
    public void Start(
        IReadOnlyList<OnboardingProvider> providers,
        IReadOnlyCollection<string>? configuredProviderIds = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? liveModels = null,
        IReadOnlyList<OnboardingAgent>? agents = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ImmutableArray<OnboardingProvider> providerArray = [.. providers];
        ImmutableArray<string> configured = configuredProviderIds is null
            ? ImmutableArray<string>.Empty
            : [.. configuredProviderIds];
        ImmutableArray<OnboardingAgent> agentArray = agents is null
            ? ImmutableArray<OnboardingAgent>.Empty
            : [.. agents];
        ImmutableDictionary<string, ImmutableArray<string>> live = ImmutableDictionary.Create<string, ImmutableArray<string>>(
            StringComparer.OrdinalIgnoreCase);
        if (liveModels is not null)
        {
            foreach (KeyValuePair<string, IReadOnlyList<string>> pair in liveModels)
            {
                live = live.SetItem(pair.Key, [.. pair.Value]);
            }
        }

        _buffer.Clear();
        _ = _store.Dispatch(new HarborAppMsg.Onboarding(new OnboardingMsg.Start(
            providerArray, configured, live, agentArray)));
    }

    /// <summary>Cancel from any active step, clearing the host key buffer.</summary>
    public void Cancel()
    {
        _ = _store.Dispatch(new HarborAppMsg.Onboarding(new OnboardingMsg.Cancel()));
        _buffer.Clear();
    }

    /// <summary>Route a legacy console key; same contract as the old OnboardingFlow.</summary>
    public bool HandleKey(ConsoleKeyInfo key)
    {
        if (IsComplete || Step == OnboardingStep.Idle)
        {
            return false;
        }

        if (key.Key == ConsoleKey.Escape)
        {
            Cancel();
            return true;
        }

        if (key.Key == ConsoleKey.Enter)
        {
            if (Dialog.Kind == OnboardingDialogKind.Prompt && OnboardingReducer.IsCancelFocused(Dialog))
            {
                Cancel();
                return true;
            }

            CommitCurrentStep();
            return true;
        }

        if (key.Key is ConsoleKey.Tab or ConsoleKey.LeftArrow or ConsoleKey.RightArrow)
        {
            bool forward = key.Key != ConsoleKey.LeftArrow;
            _ = _store.Dispatch(new HarborAppMsg.Onboarding(new OnboardingMsg.Focus(forward)));
            return true;
        }

        if (Step == OnboardingStep.Auth)
        {
            if (key.Key == ConsoleKey.Backspace)
            {
                RemoveAuthChar();
                return true;
            }

            if (AcceptsTypedChar(key))
            {
                AppendAuthChar(key.KeyChar);
                return true;
            }

            return false;
        }

        if (Dialog.Kind != OnboardingDialogKind.Prompt)
        {
            return false;
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            _ = _store.Dispatch(new HarborAppMsg.Onboarding(new OnboardingMsg.Backspace()));
            return true;
        }

        if (AcceptsTypedChar(key))
        {
            _ = _store.Dispatch(new HarborAppMsg.Onboarding(new OnboardingMsg.AppendInput(key.KeyChar.ToString())));
            return true;
        }

        return false;
    }

    /// <summary>Route a decoded kitty key; releases apply nothing.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (IsComplete || Step == OnboardingStep.Idle)
        {
            return false;
        }

        if (key.EventType == KeyEventType.Release)
        {
            return false;
        }

        if (key.Key == KeyCode.Escape)
        {
            Cancel();
            return true;
        }

        if (key.Key == KeyCode.Enter)
        {
            if (Dialog.Kind == OnboardingDialogKind.Prompt && OnboardingReducer.IsCancelFocused(Dialog))
            {
                Cancel();
                return true;
            }

            CommitCurrentStep();
            return true;
        }

        if (key.Key is KeyCode.Tab or KeyCode.Left or KeyCode.Right)
        {
            bool forward = key.Key != KeyCode.Left;
            _ = _store.Dispatch(new HarborAppMsg.Onboarding(new OnboardingMsg.Focus(forward)));
            return true;
        }

        if (Step == OnboardingStep.Auth)
        {
            if (key.Key == KeyCode.Backspace)
            {
                RemoveAuthChar();
                return true;
            }

            if (key.Key == KeyCode.Char)
            {
                if (key.Modifiers.IsCommandModifier())
                {
                    return false;
                }

                string text = key.Character.ToString();
                if (text.Length == 0 || char.IsControl(text[0]))
                {
                    return false;
                }

                foreach (char c in text)
                {
                    _buffer.Append(new Rune(c));
                }

                _ = _store.Dispatch(new HarborAppMsg.Onboarding(new OnboardingMsg.KeyLengthChanged(_buffer.Length)));
                return true;
            }

            return false;
        }

        if (Dialog.Kind != OnboardingDialogKind.Prompt)
        {
            return false;
        }

        if (key.Key == KeyCode.Backspace)
        {
            _ = _store.Dispatch(new HarborAppMsg.Onboarding(new OnboardingMsg.Backspace()));
            return true;
        }

        if (key.Key == KeyCode.Char)
        {
            if (key.Modifiers.IsCommandModifier())
            {
                return false;
            }

            string text = key.Character.ToString();
            if (text.Length == 0 || char.IsControl(text[0]))
            {
                return false;
            }

            _ = _store.Dispatch(new HarborAppMsg.Onboarding(new OnboardingMsg.AppendInput(text)));
            return true;
        }

        return false;
    }

    /// <summary>
    ///     Persists a completed outcome (key save, then settings patch) and clears
    ///     the secret buffer. Returns the single system line the host appends.
    /// </summary>
    public async Task<string> FinishAsync(CancellationToken ct)
    {
        try
        {
            Maybe<OnboardingResult> outcome = State.Result;
            if (outcome.HasNoValue)
            {
                return "Setup cancelled — config unchanged.";
            }

            OnboardingResult result = outcome.Value;
            if (!result.Completed)
            {
                return "Setup cancelled — config unchanged.";
            }

            if (_settings is null)
            {
                return "! Setup was not saved: settings client is unavailable.";
            }

            if (!result.KeyAlreadyConfigured && !_buffer.IsEmpty)
            {
                Result<ProviderAuthStatusInfo> keyed = await _settings
                    .SetProviderApiKeyAsync(result.ProviderId, _buffer.Trimmed(), ct).ConfigureAwait(false);
                if (keyed.IsFailure)
                {
                    return $"! API key was not saved: {keyed.Error}";
                }
            }

            Result<HarborSettings> saved = await _settings.UpdateSettingsAsync(
                new HarborSettingsPatch(
                    DefaultProvider: result.ProviderId,
                    DefaultModel: result.Model,
                    DefaultAgent: result.Agent,
                    OnboardingCompleted: true),
                ct).ConfigureAwait(false);
            if (saved.IsFailure)
            {
                return $"! Setup was not saved: {saved.Error}";
            }

            return $"Setup complete: {result.ProviderId} / {result.Model} / {result.Agent}.";
        }
        finally
        {
            _buffer.Clear();
        }
    }

    private void CommitCurrentStep()
    {
        if (Step == OnboardingStep.Auth)
        {
            int length = _buffer.Trimmed().Length;
            if (length > 0)
            {
                _ = _buffer.Trim();
            }

            _ = _store.Dispatch(new HarborAppMsg.Onboarding(new OnboardingMsg.CommitAuth(length)));
            return;
        }

        _ = _store.Dispatch(new HarborAppMsg.Onboarding(new OnboardingMsg.Next()));
    }

    private void AppendAuthChar(char c)
    {
        _buffer.Append(new Rune(c));
        _ = _store.Dispatch(new HarborAppMsg.Onboarding(new OnboardingMsg.KeyLengthChanged(_buffer.Length)));
    }

    private void RemoveAuthChar()
    {
        if (_buffer.Length == 0)
        {
            return;
        }

        _buffer.RemoveLast();
        _ = _store.Dispatch(new HarborAppMsg.Onboarding(new OnboardingMsg.KeyLengthChanged(_buffer.Length)));
    }

    private static bool AcceptsTypedChar(ConsoleKeyInfo key) =>
        (key.Modifiers & (ConsoleModifiers.Control | ConsoleModifiers.Alt)) == 0
        && !char.IsControl(key.KeyChar);
}

using System.Collections.Immutable;

namespace Harbor.Ui.App.Onboarding;

/// <summary>First-run onboarding steps.</summary>
public enum OnboardingStep
{
    Idle,
    Welcome,
    Provider,
    Auth,
    Model,
    Agent,
    Done,
    Finished,
}

/// <summary>Provider catalogue entry for the onboarding picker.</summary>
public sealed record OnboardingProvider(
    string Id,
    string DisplayName,
    string DefaultModel,
    bool RequiresApiKey,
    string? SetupHint);

/// <summary>Agent catalogue entry for the onboarding picker.</summary>
public sealed record OnboardingAgent(
    string Id,
    string DisplayName);

/// <summary>
///     Terminal outcome of the onboarding flow (ADR-088 S5). The raw key never
///     appears here; the host buffer persists it before the result is consumed.
/// </summary>
public sealed record OnboardingResult(
    bool Completed,
    string ProviderId,
    string Model,
    bool KeyAlreadyConfigured,
    string Agent);

/// <summary>Renderer-neutral dialog kind painted by the host dialog overlay.</summary>
public enum OnboardingDialogKind
{
    None,
    Alert,
    Prompt,
}

/// <summary>One button of the onboarding dialog mirror.</summary>
public sealed record OnboardingDialogButton(string Label, string Id);

/// <summary>Immutable dialog content mirrored from UI state onto the renderer overlay.</summary>
public sealed record OnboardingDialogState
{
    public static readonly OnboardingDialogState Hidden = new();

    public bool Visible { get; init; }

    public OnboardingDialogKind Kind { get; init; } = OnboardingDialogKind.None;

    public string Title { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    public string Input { get; init; } = string.Empty;

    public ImmutableArray<OnboardingDialogButton> Buttons { get; init; } = ImmutableArray<OnboardingDialogButton>.Empty;

    public int FocusedButtonIndex { get; init; }

    public static OnboardingDialogState ShowAlert(string title, string message, string okLabel = "OK") =>
        new()
        {
            Visible = true,
            Kind = OnboardingDialogKind.Alert,
            Title = title ?? string.Empty,
            Message = message ?? string.Empty,
            Input = string.Empty,
            Buttons = [new OnboardingDialogButton(okLabel, "ok")],
            FocusedButtonIndex = 0,
        };

    public static OnboardingDialogState ShowPrompt(
        string title,
        string message,
        string defaultValue = "",
        string okLabel = "OK",
        string cancelLabel = "Cancel") =>
        new()
        {
            Visible = true,
            Kind = OnboardingDialogKind.Prompt,
            Title = title ?? string.Empty,
            Message = message ?? string.Empty,
            Input = defaultValue ?? string.Empty,
            Buttons =
            [
                new OnboardingDialogButton(okLabel, "ok"),
                new OnboardingDialogButton(cancelLabel, "cancel"),
            ],
            FocusedButtonIndex = 0,
        };

    public OnboardingDialogState Dismiss() => this with { Visible = false };

    public OnboardingDialogState CycleFocus(bool forward)
    {
        if (Buttons.Length == 0)
        {
            return this;
        }

        int next = forward
            ? (FocusedButtonIndex + 1) % Buttons.Length
            : (FocusedButtonIndex - 1 + Buttons.Length) % Buttons.Length;
        return this with { FocusedButtonIndex = next };
    }

    public OnboardingDialogState AppendInput(string text) =>
        Kind == OnboardingDialogKind.Prompt ? this with { Input = Input + text } : this;

    public OnboardingDialogState Backspace() =>
        Kind == OnboardingDialogKind.Prompt && Input.Length > 0
            ? this with { Input = Input[..^1] }
            : this;
}

/// <summary>
///     Immutable onboarding slice stored in <c>HarborUiState.Onboarding</c>.
///     Contains catalogue rows, step/dialog state and a masked key length only —
///     never the raw key text.
/// </summary>
public sealed record OnboardingUiState
{
    public const int MaxListedEntries = 10;

    public static readonly OnboardingUiState Empty = new();

    public OnboardingStep Step { get; init; } = OnboardingStep.Idle;

    public OnboardingDialogState Dialog { get; init; } = OnboardingDialogState.Hidden;

    public ImmutableArray<OnboardingProvider> Providers { get; init; } = ImmutableArray<OnboardingProvider>.Empty;

    public ImmutableArray<OnboardingAgent> Agents { get; init; } = ImmutableArray<OnboardingAgent>.Empty;

    public ImmutableHashSet<string> ConfiguredProviderIds { get; init; } =
        ImmutableHashSet<string>.Empty.WithComparer(StringComparer.OrdinalIgnoreCase);

    public ImmutableDictionary<string, ImmutableArray<string>> LiveModels { get; init; } =
        ImmutableDictionary<string, ImmutableArray<string>>.Empty.WithComparers(StringComparer.OrdinalIgnoreCase);

    public OnboardingProvider? SelectedProvider { get; init; }

    public string Model { get; init; } = string.Empty;

    public string ModelPrefill { get; init; } = string.Empty;

    public string Agent { get; init; } = string.Empty;

    public int KeyLength { get; init; }

    public bool KeyAlreadyConfigured { get; init; }

    public CSharpFunctionalExtensions.Maybe<OnboardingResult> Result { get; init; } =
        CSharpFunctionalExtensions.Maybe<OnboardingResult>.None;

    public bool IsComplete => Step == OnboardingStep.Finished;

    public bool IsActive => Step is not OnboardingStep.Idle and not OnboardingStep.Finished;
}

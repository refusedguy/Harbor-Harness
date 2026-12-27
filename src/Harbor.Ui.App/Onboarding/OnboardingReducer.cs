using System.Collections.Immutable;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models.Identifiers;

namespace Harbor.Ui.App.Onboarding;

/// <summary>Pure onboarding transitions; password/key text is never part of a message.</summary>
public abstract record OnboardingMsg
{
    public sealed record Start(
        ImmutableArray<OnboardingProvider> Providers,
        ImmutableArray<string> ConfiguredProviderIds,
        ImmutableDictionary<string, ImmutableArray<string>> LiveModels,
        ImmutableArray<OnboardingAgent> Agents) : OnboardingMsg;

    public sealed record Next : OnboardingMsg;

    public sealed record CommitAuth(int KeyLength) : OnboardingMsg;

    public sealed record KeyLengthChanged(int KeyLength) : OnboardingMsg;

    public sealed record Focus(bool Forward) : OnboardingMsg;

    public sealed record AppendInput(string Text) : OnboardingMsg;

    public sealed record Backspace : OnboardingMsg;

    public sealed record Cancel : OnboardingMsg;
}

/// <summary>Pure reducer for <see cref="OnboardingUiState" />.</summary>
public static class OnboardingReducer
{
    private const string CancelButtonId = "cancel";

    public static OnboardingUiState Reduce(OnboardingUiState state, OnboardingMsg msg) => msg switch
    {
        OnboardingMsg.Start start => Start(state, start),
        OnboardingMsg.Next => Next(state),
        OnboardingMsg.CommitAuth auth => CommitAuth(state, auth.KeyLength),
        OnboardingMsg.KeyLengthChanged key => state.Step == OnboardingStep.Auth
            ? state with { KeyLength = Math.Max(0, key.KeyLength) }
            : state,
        OnboardingMsg.Focus focus => state with { Dialog = state.Dialog.CycleFocus(focus.Forward) },
        OnboardingMsg.AppendInput input => state with { Dialog = state.Dialog.AppendInput(input.Text) },
        OnboardingMsg.Backspace => state with { Dialog = state.Dialog.Backspace() },
        OnboardingMsg.Cancel => Cancel(state),
        _ => state,
    };

    private static OnboardingUiState Start(OnboardingUiState state, OnboardingMsg.Start start)
    {
        if (state.Step is not OnboardingStep.Idle and not OnboardingStep.Finished)
        {
            return state;
        }

        var configured = ImmutableHashSet.CreateRange(StringComparer.OrdinalIgnoreCase, start.ConfiguredProviderIds);
        var live = ImmutableDictionary.Create<string, ImmutableArray<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, ImmutableArray<string>> pair in start.LiveModels)
        {
            live = live.SetItem(pair.Key, pair.Value);
        }

        var next = state with
        {
            Providers = start.Providers,
            Agents = start.Agents,
            ConfiguredProviderIds = configured,
            LiveModels = live,
            SelectedProvider = null,
            Model = string.Empty,
            ModelPrefill = string.Empty,
            Agent = string.Empty,
            KeyLength = 0,
            KeyAlreadyConfigured = false,
            Result = Maybe<OnboardingResult>.None,
        };

        if (next.Providers.Length == 0)
        {
            return Cancel(next);
        }

        return next with
        {
            Step = OnboardingStep.Welcome,
            Dialog = OnboardingDialogState.ShowAlert(
                "Welcome to Harbor",
                "Set up your AI coding agent in 30 seconds.\nEnter = next, Esc = cancel.",
                "Next"),
        };
    }

    private static OnboardingUiState Next(OnboardingUiState state) => state.Step switch
    {
        OnboardingStep.Welcome => ShowProvider(state, null),
        OnboardingStep.Provider => TryCommitProvider(state, state.Dialog.Input),
        OnboardingStep.Auth => CommitAuth(state, state.KeyLength),
        OnboardingStep.Model => TryCommitModel(state, state.Dialog.Input),
        OnboardingStep.Agent => TryCommitAgent(state, state.Dialog.Input),
        OnboardingStep.Done => FinishCompleted(state),
        _ => state,
    };

    private static OnboardingUiState CommitAuth(OnboardingUiState state, int keyLength)
    {
        if (state.Step != OnboardingStep.Auth)
        {
            return state;
        }

        return keyLength <= 0
            ? ShowAuth(state, "Key must not be empty (Esc to cancel).")
            : ShowModel(state, null);
    }

    private static OnboardingUiState ShowProvider(OnboardingUiState state, string? error)
    {
        int shown = Math.Min(state.Providers.Length, OnboardingUiState.MaxListedEntries);
        var lines = new List<string>(shown + 3);
        if (!string.IsNullOrEmpty(error))
        {
            lines.Add(error);
        }

        for (int i = 0; i < shown; i++)
        {
            OnboardingProvider p = state.Providers[i];
            string tag = p.RequiresApiKey ? string.Empty : " (no key needed)";
            lines.Add($"  [{i + 1}] {p.Id} — {p.DisplayName}{tag}");
        }

        if (shown < state.Providers.Length)
        {
            lines.Add($"  …and {state.Providers.Length - shown} more (type the id)");
        }

        lines.Add("Type a number or id (Esc to cancel).");
        return state with
        {
            Step = OnboardingStep.Provider,
            Dialog = OnboardingDialogState.ShowPrompt(
                "Pick a provider", string.Join('\n', lines), string.Empty, "Next", "Cancel"),
        };
    }

    private static OnboardingUiState TryCommitProvider(OnboardingUiState state, string rawInput)
    {
        string input = rawInput.Trim();
        if (input.Length == 0)
        {
            return ShowProvider(state, "Type a number or id to continue.");
        }

        if (int.TryParse(input, out int idx) && idx >= 1 && idx <= state.Providers.Length)
        {
            return SelectProvider(state, state.Providers[idx - 1]);
        }

        for (int i = 0; i < state.Providers.Length; i++)
        {
            if (string.Equals(state.Providers[i].Id, input, StringComparison.OrdinalIgnoreCase))
            {
                return SelectProvider(state, state.Providers[i]);
            }
        }

        return ShowProvider(state, $"Unknown provider '{input}'. Type a number or id.");
    }

    private static OnboardingUiState SelectProvider(OnboardingUiState state, OnboardingProvider provider)
    {
        bool alreadyConfigured = provider.RequiresApiKey && state.ConfiguredProviderIds.Contains(provider.Id);
        var next = state with
        {
            SelectedProvider = provider,
            KeyLength = 0,
            KeyAlreadyConfigured = alreadyConfigured,
        };
        return !provider.RequiresApiKey || alreadyConfigured
            ? ShowModel(next, null)
            : ShowAuth(next, null);
    }

    private static OnboardingUiState ShowAuth(OnboardingUiState state, string? error)
    {
        string message = state.SelectedProvider?.SetupHint is not null
            ? string.IsNullOrEmpty(error)
                ? $"{state.SelectedProvider.SetupHint}\nPaste the API key and press Enter (Esc to cancel)."
                : $"{error}\n{state.SelectedProvider.SetupHint}\nPaste the API key and press Enter (Esc to cancel)."
            : string.IsNullOrEmpty(error)
                ? "Paste the API key and press Enter (Esc to cancel)."
                : $"{error}\nPaste the API key and press Enter (Esc to cancel).";
        return state with
        {
            Step = OnboardingStep.Auth,
            Dialog = OnboardingDialogState.ShowPrompt(
                $"API key — {state.SelectedProvider?.Id}",
                message,
                string.Empty,
                "Next",
                "Cancel"),
        };
    }

    private static OnboardingUiState ShowModel(OnboardingUiState state, string? error)
    {
        string providerId = state.SelectedProvider?.Id ?? string.Empty;
        string defaultModel = $"{providerId}/{state.SelectedProvider?.DefaultModel}";
        if (state.LiveModels.TryGetValue(providerId, out ImmutableArray<string> live) && live.Length > 0)
        {
            return state with
            {
                Step = OnboardingStep.Model,
                ModelPrefill = string.Empty,
                Dialog = OnboardingDialogState.ShowPrompt(
                    $"Pick a model — {providerId}",
                    BuildLiveModelMessage(error, live, defaultModel),
                    string.Empty,
                    "Done",
                    "Cancel"),
            };
        }

        string message = string.IsNullOrEmpty(error)
            ? $"Default model: {defaultModel}\nPress Enter for default, or type a model name."
            : $"{error}\nDefault model: {defaultModel}\nPress Enter for default, or type a model name.";
        string prefill = state.SelectedProvider?.DefaultModel ?? string.Empty;
        return state with
        {
            Step = OnboardingStep.Model,
            ModelPrefill = prefill,
            Dialog = OnboardingDialogState.ShowPrompt(
                $"Pick a model — {providerId}", message, prefill, "Done", "Cancel"),
        };
    }

    private static string BuildLiveModelMessage(string? error, ImmutableArray<string> live, string defaultModel)
    {
        int shown = Math.Min(live.Length, OnboardingUiState.MaxListedEntries);
        var lines = new List<string>(shown + 3);
        if (!string.IsNullOrEmpty(error))
        {
            lines.Add(error);
        }

        for (int i = 0; i < shown; i++)
        {
            lines.Add($"  [{i + 1}] {live[i]}");
        }

        if (shown < live.Length)
        {
            lines.Add($"  …and {live.Length - shown} more (type the id)");
        }

        lines.Add($"Type a number or id, Enter for {defaultModel}.");
        return string.Join('\n', lines);
    }

    private static OnboardingUiState TryCommitModel(OnboardingUiState state, string rawInput)
    {
        if (state.SelectedProvider is null)
        {
            return ShowProvider(state, "Pick a provider first.");
        }

        string providerId = state.SelectedProvider.Id;
        string defaultModel = $"{providerId}/{state.SelectedProvider.DefaultModel}";
        string input = rawInput.Trim();
        if (input.Length == 0)
        {
            return FinishModel(state, defaultModel);
        }

        if (input.Equals(state.ModelPrefill, StringComparison.Ordinal))
        {
            return FinishModel(state, defaultModel);
        }

        if (state.ModelPrefill.Length > 0 && input.StartsWith(state.ModelPrefill, StringComparison.Ordinal))
        {
            input = input[state.ModelPrefill.Length..].Trim();
            if (input.Length == 0)
            {
                return FinishModel(state, defaultModel);
            }
        }

        if (state.LiveModels.TryGetValue(providerId, out ImmutableArray<string> live) && live.Length > 0
            && int.TryParse(input, out int idx) && idx >= 1 && idx <= live.Length)
        {
            return FinishModel(state, $"{providerId}/{live[idx - 1]}");
        }

        return FinishModel(state, QualifyToSelectedProvider(state, input));
    }

    private static string QualifyToSelectedProvider(OnboardingUiState state, string modelId)
    {
        if (ModelRef.TryParse(modelId) is { IsSuccess: true, Value: var typed })
        {
            return typed.ToString();
        }

        var qualified = ModelRef.Qualify(state.SelectedProvider?.Id, modelId);
        return qualified.Map(static reference => reference.ToString()).GetValueOrDefault(modelId);
    }

    private static OnboardingUiState FinishModel(OnboardingUiState state, string model) =>
        ShowAgent(state with { Model = model }, null);

    private static OnboardingUiState ShowAgent(OnboardingUiState state, string? error)
    {
        int capacity = Math.Min(state.Agents.Length, OnboardingUiState.MaxListedEntries) + 3;
        var lines = new List<string>(capacity);
        if (!string.IsNullOrEmpty(error))
        {
            lines.Add(error);
        }

        if (state.Agents.Length == 0)
        {
            lines.Add("No agents registered.");
        }
        else
        {
            int shown = Math.Min(state.Agents.Length, OnboardingUiState.MaxListedEntries);
            for (int i = 0; i < shown; i++)
            {
                OnboardingAgent a = state.Agents[i];
                string tag = string.Equals(a.Id, AgentName.Fallback, StringComparison.OrdinalIgnoreCase)
                    ? " (default)"
                    : string.Empty;
                lines.Add($"  [{i + 1}] {a.Id} — {a.DisplayName}{tag}");
            }

            if (shown < state.Agents.Length)
            {
                lines.Add($"  …and {state.Agents.Length - shown} more (type the id)");
            }
        }

        lines.Add($"Type a number or id, Enter for {DefaultAgentName(state)} (Esc to cancel).");
        return state with
        {
            Step = OnboardingStep.Agent,
            Dialog = OnboardingDialogState.ShowPrompt(
                "Pick a default agent", string.Join('\n', lines), string.Empty, "Done", "Cancel"),
        };
    }

    private static OnboardingUiState TryCommitAgent(OnboardingUiState state, string rawInput)
    {
        string input = rawInput.Trim();
        if (input.Length == 0)
        {
            return FinishAgent(state, DefaultAgentName(state));
        }

        if (int.TryParse(input, out int idx) && idx >= 1 && idx <= state.Agents.Length)
        {
            return FinishAgent(state, state.Agents[idx - 1].Id);
        }

        for (int i = 0; i < state.Agents.Length; i++)
        {
            if (string.Equals(state.Agents[i].Id, input, StringComparison.OrdinalIgnoreCase))
            {
                return FinishAgent(state, state.Agents[i].Id);
            }
        }

        return ShowAgent(state, $"Unknown agent '{input}'. Type a number or id.");
    }

    private static string DefaultAgentName(OnboardingUiState state) =>
        state.Agents.Length > 0 ? state.Agents[0].Id : AgentName.Fallback;

    private static OnboardingUiState FinishAgent(OnboardingUiState state, string agent)
    {
        var next = state with { Agent = agent, Step = OnboardingStep.Done };
        string keyLine = state.SelectedProvider is not null && !state.SelectedProvider.RequiresApiKey
            ? "API key: not needed (local)"
            : state.KeyAlreadyConfigured
                ? "API key: already configured"
                : "API key: saved";
        return next with
        {
            Dialog = OnboardingDialogState.ShowAlert(
                "Setup complete!",
                $"Provider: {state.SelectedProvider?.Id}\nModel: {state.Model}\nAgent: {agent}\n{keyLine}\nPress Enter to start.",
                "Start"),
        };
    }

    private static OnboardingUiState FinishCompleted(OnboardingUiState state)
    {
        if (state.Step != OnboardingStep.Done)
        {
            return state;
        }

        return state with
        {
            Step = OnboardingStep.Finished,
            Result = Maybe.From(new OnboardingResult(
                true,
                state.SelectedProvider?.Id ?? string.Empty,
                state.Model,
                state.KeyAlreadyConfigured,
                state.Agent)),
            Dialog = state.Dialog.Dismiss(),
        };
    }

    private static OnboardingUiState Cancel(OnboardingUiState state) =>
        state with
        {
            Step = OnboardingStep.Finished,
            Result = Maybe.From(new OnboardingResult(
                false, string.Empty, string.Empty, false, string.Empty)),
            Dialog = state.Dialog.Dismiss(),
        };

    internal static bool IsCancelFocused(OnboardingDialogState dialog)
    {
        if (dialog.Buttons.Length == 0)
        {
            return false;
        }

        int index = Math.Clamp(dialog.FocusedButtonIndex, 0, dialog.Buttons.Length - 1);
        return string.Equals(dialog.Buttons[index].Id, CancelButtonId, StringComparison.Ordinal);
    }
}

using CSharpFunctionalExtensions;
using Harbor.Ipc;
using Harbor.Ui.App.Auth;
using Harbor.Ui.App.Overlays;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>
///     Providers panel (ADR-088 S5): preset catalogue with masked auth status,
///     key prompt or auth modal, and a secret-free connection probe through
///     <see cref="IHarborSettingsClient" />.
/// </summary>
public sealed class ProvidersCommand : IHarborCommand
{
    public async Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (ctx.Ports.HasProviderAuthModal)
        {
            await ctx.Ports.OpenProviderAuthModalAsync(ExtractProviderArgument(ctx.RawInput), ct)
                .ConfigureAwait(false);
            return;
        }

        Dictionary<string, bool> configured = new(StringComparer.OrdinalIgnoreCase);
        if (ctx.Ports.SettingsClient is { } settings)
        {
            Result<AuthStatusSnapshot> status = await settings.GetAuthStatusAsync(ct).ConfigureAwait(false);
            if (status.IsSuccess)
            {
                foreach (ProviderAuthStatusInfo info in status.Value.Providers)
                {
                    configured[info.ProviderId] = info.Configured;
                }
            }
        }

        var seeds = new List<ProviderSeed>(ctx.Ports.ProviderAuthPresets.Count);
        foreach (ProviderAuthPreset preset in ctx.Ports.ProviderAuthPresets)
        {
            bool hasKey = configured.TryGetValue(preset.Id, out bool value) && value;
            seeds.Add(new ProviderSeed(
                preset.Id, preset.DisplayName, preset.Description, preset.RequiresApiKey, hasKey));
        }

        var model = new ProviderPanelModel();
        model.Show(seeds);

        var items = new List<CommandMenuItem>(model.Results.Count);
        for (int i = 0; i < model.Results.Count; i++)
        {
            ProviderPanelEntry entry = model.Results[i];
            items.Add(new CommandMenuItem(entry.Id, entry.Title, entry.Detail, Group: entry.Group));
        }

        ctx.Ports.ShowMenu(
            "Providers",
            "providers",
            items,
            (selected, frameCt) => HandleProviderAsync(ctx, selected, frameCt));
        ctx.Ports.WakeUp();
    }

    private static string? ExtractProviderArgument(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return null;
        }

        string[] parts = rawInput.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 ? parts[1] : null;
    }

    private static Task HandleProviderAsync(CommandContext ctx, string selectedId, CancellationToken ct)
    {
        ProviderAuthPreset? preset = null;
        IReadOnlyList<ProviderAuthPreset> presets = ctx.Ports.ProviderAuthPresets;
        for (int i = 0; i < presets.Count; i++)
        {
            if (string.Equals(presets[i].Id, selectedId, StringComparison.OrdinalIgnoreCase))
            {
                preset = presets[i];
                break;
            }
        }

        if (preset is null)
        {
            ctx.Writer($"! Unknown provider '{selectedId}'.");
            ctx.Ports.HidePalette();
            ctx.Ports.WakeUp();
            return Task.CompletedTask;
        }

        if (!preset.RequiresApiKey)
        {
            return CheckHealthAsync(ctx, preset.Id, ct);
        }

        ctx.Ports.ShowPromptInput(
            $"providers / {preset.Id}",
            $"providers / {preset.Id}",
            "paste API key...",
            (key, frameCt) => SaveKeyAsync(ctx, preset.Id, key, frameCt));
        ctx.Ports.WakeUp();
        return Task.CompletedTask;
    }

    private static async Task SaveKeyAsync(CommandContext ctx, string providerId, string key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            ctx.Writer("No key entered — cancelled.");
            ctx.Ports.HidePalette();
            ctx.Ports.WakeUp();
            return;
        }

        if (ctx.Ports.SettingsClient is not { } settings)
        {
            ctx.Writer("✗ Failed: provider auth is unavailable in this host.");
            ctx.Ports.HidePalette();
            ctx.Ports.WakeUp();
            return;
        }

        Result<ProviderAuthStatusInfo> saved = await settings
            .SetProviderApiKeyAsync(providerId, key.Trim(), ct).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            ctx.Writer($"✗ Failed: {saved.Error}");
            ctx.Ports.HidePalette();
            ctx.Ports.WakeUp();
            return;
        }

        ctx.Writer($"✓ API key saved for {providerId}");
        await CheckHealthAsync(ctx, providerId, ct).ConfigureAwait(false);
    }

    private static async Task CheckHealthAsync(CommandContext ctx, string providerId, CancellationToken ct)
    {
        if (ctx.Ports.SettingsClient is not { } settings)
        {
            ctx.Ports.HidePalette();
            ctx.Ports.WakeUp();
            return;
        }

        ctx.Writer($"  ⏳ Testing connection to {providerId}…");
        Result<ProviderTestResult> result = await settings.TestProviderAsync(providerId, ct).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            ProviderTestResult probe = result.Value;
            if (probe.Ok)
            {
                ctx.Writer(
                    $"  ✓ Connection OK — {(string.IsNullOrWhiteSpace(probe.Model) ? "reachable" : probe.Model)}, {probe.LatencyMs} ms.");
            }
            else
            {
                ctx.Writer($"  ⚠ Connection test failed: {probe.Error}");
                ctx.Writer($"    Fix the key later with `/auth reset {providerId}`.");
            }
        }
        else
        {
            ctx.Writer($"  ⚠ Connection test failed: {result.Error}");
            ctx.Writer($"    Fix the key later with `/auth reset {providerId}`.");
        }

        ctx.Ports.HidePalette();
        ctx.Ports.WakeUp();
    }
}

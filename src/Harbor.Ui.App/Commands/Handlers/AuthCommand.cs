using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Ipc;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Auth menu: list / set / remove API keys via the settings client (ADR-088 S5).</summary>
public sealed class AuthCommand : IHarborCommand
{
    public Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ctx.Ports.ShowMenu(
            "Auth",
            "auth",
            [
                new CommandMenuItem("list", "List Configured Keys", "Show configured providers", Group: "Actions"),
                new CommandMenuItem("set", "Set API Key", "Configure API key for a provider", Group: "Actions"),
                new CommandMenuItem("reset", "Remove API Key", "Clear stored key for a provider", Group: "Actions"),
            ],
            (id, frameCt) => HandleMenuAsync(ctx, id, frameCt));
        ctx.Ports.WakeUp();
        return Task.CompletedTask;
    }

    private static async Task HandleMenuAsync(CommandContext ctx, string id, CancellationToken ct)
    {
        if (id == "list")
        {
            await ListKeysAsync(ctx, ct).ConfigureAwait(false);
            return;
        }

        if (id == "reset")
        {
            await ShowResetListAsync(ctx, ct).ConfigureAwait(false);
            return;
        }

        if (id == "set")
        {
            await ShowSetListAsync(ctx, ct).ConfigureAwait(false);
        }
    }

    private static async Task ListKeysAsync(CommandContext ctx, CancellationToken ct)
    {
        if (ctx.Ports.SettingsClient is not { } settings)
        {
            ctx.Writer("! Provider auth is unavailable in this host.");
            ctx.Ports.HidePalette();
            ctx.Ports.WakeUp();
            return;
        }

        Result<AuthStatusSnapshot> keysResult = await settings.GetAuthStatusAsync(ct).ConfigureAwait(false);
        if (keysResult.IsSuccess)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Configured API keys:");
            foreach (ProviderAuthStatusInfo status in keysResult.Value.Providers)
            {
                sb.AppendLine($"  {status.ProviderId}: {(status.Configured ? "set" : "missing")}");
            }
            ctx.Writer(sb.ToString());
        }
        else
        {
            ctx.Writer($"! {keysResult.Error}");
        }

        ctx.Ports.HidePalette();
        ctx.Ports.WakeUp();
    }

    private static async Task ShowResetListAsync(CommandContext ctx, CancellationToken ct)
    {
        if (ctx.Ports.SettingsClient is not { } settings)
        {
            ctx.Writer("! Provider auth is unavailable in this host.");
            ctx.Ports.HidePalette();
            ctx.Ports.WakeUp();
            return;
        }

        Result<AuthStatusSnapshot> keysResult = await settings.GetAuthStatusAsync(ct).ConfigureAwait(false);
        if (keysResult.IsSuccess)
        {
            var providerItems = keysResult.Value.Providers
                .Select(p => new CommandMenuItem(p.ProviderId, p.ProviderId, Group: "Providers"))
                .ToList();
            ctx.Ports.ShowMenu(
                "Remove API Key",
                "auth / reset",
                providerItems,
                (providerId, frameCt) => RemoveKeyAsync(ctx, providerId, frameCt));
            ctx.Ports.WakeUp();
            return;
        }

        ctx.Writer($"! {keysResult.Error}");
        ctx.Ports.HidePalette();
        ctx.Ports.WakeUp();
    }

    private static async Task RemoveKeyAsync(CommandContext ctx, string providerId, CancellationToken ct)
    {
        if (ctx.Ports.SettingsClient is not { } settings)
        {
            ctx.Writer("! Provider auth is unavailable in this host.");
            ctx.Ports.HidePalette();
            ctx.Ports.WakeUp();
            return;
        }

        Result<ProviderAuthStatusInfo> result = await settings
            .ClearProviderApiKeyAsync(providerId, ct).ConfigureAwait(false);
        ctx.Writer(result.IsSuccess
            ? $"✓ API key removed for {providerId}"
            : $"✗ Failed: {result.Error}");
        ctx.Ports.HidePalette();
        ctx.Ports.WakeUp();
    }

    private static async Task ShowSetListAsync(CommandContext ctx, CancellationToken ct)
    {
        if (ctx.Ports.HasProviderAuthModal)
        {
            ctx.Ports.HidePalette();
            await ctx.Ports.OpenProviderAuthModalAsync(null, ct).ConfigureAwait(false);
            ctx.Ports.WakeUp();
            return;
        }

        var providerItems = ctx.Ports.ProviderAuthPresets
            .Select(p => new CommandMenuItem(p.Id, p.DisplayName, p.Description, Group: "Providers"))
            .ToList();
        ctx.Ports.ShowMenu(
            "Set API Key",
            "auth / set",
            providerItems,
            (providerId, frameCt) =>
            {
                ShowKeyInput(ctx, providerId);
                frameCt.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            });
        ctx.Ports.WakeUp();
    }

    private static void ShowKeyInput(CommandContext ctx, string providerId)
    {
        ctx.Ports.ShowPromptInput(
            $"auth / set / {providerId}",
            $"auth / set / {providerId}",
            "paste API key...",
            (key, frameCt) => SaveKeyAsync(ctx, providerId, key, frameCt));
        ctx.Ports.WakeUp();
    }

    private static async Task SaveKeyAsync(CommandContext ctx, string providerId, string key, CancellationToken ct)
    {
        if (ctx.Ports.SettingsClient is not { } settings)
        {
            ctx.Writer("! Provider auth is unavailable in this host.");
            ctx.Ports.HidePalette();
            ctx.Ports.WakeUp();
            return;
        }

        Result<ProviderAuthStatusInfo> result = await settings
            .SetProviderApiKeyAsync(providerId, key, ct).ConfigureAwait(false);
        ctx.Writer(result.IsSuccess
            ? $"✓ API key saved for {providerId}"
            : $"✗ Failed: {result.Error}");
        ctx.Ports.HidePalette();
        ctx.Ports.WakeUp();
    }
}

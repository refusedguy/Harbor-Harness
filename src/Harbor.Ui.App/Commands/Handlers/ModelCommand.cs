using Harbor.Abstractions.Extensions;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Model switcher: opens the unified picker through host ports, or the host's fallback palette.</summary>
public sealed class ModelCommand : IHarborCommand
{
    public async Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        if (ctx.Ports.HasModelPicker)
        {
            await ctx.Ports.OpenModelPickerAsync(ct).ConfigureAwait(false);
            return;
        }

        await ctx.Ports.ShowModelPaletteAsync(ct).ConfigureAwait(false);
    }
}

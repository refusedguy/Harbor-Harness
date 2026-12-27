using Harbor.Abstractions.Extensions;

namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>Opens the grouped sessions picker through host ports (ADR-088 S4).</summary>
public sealed class SessionsCommand : IHarborCommand
{
    public async Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        Ensure.NotNull(ctx);
        ctx.Ports.HidePalette();
        bool handled = await ctx.Ports.OpenSessionPickerAsync(ct).ConfigureAwait(false);
        if (!handled)
        {
            ctx.Writer("⇄ переключение недоступно: хост без хранилища сессий");
        }

        ctx.Ports.WakeUp();
    }
}

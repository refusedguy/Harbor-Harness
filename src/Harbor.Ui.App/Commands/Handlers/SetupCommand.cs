namespace Harbor.Ui.App.Commands.Handlers;

/// <summary>
///     Setup entry (ADR-088 S5): <c>/setup</c> opens the interactive onboarding
///     flow, while <c>/checklist</c> keeps the read-only setup-guide surface.
/// </summary>
public sealed class SetupCommand : IHarborCommand
{
    public Task ExecuteAsync(CommandContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (string.Equals(ctx.RawId, "checklist", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Ports.OpenSetupChecklist();
            ctx.Ports.WakeUp();
            return Task.CompletedTask;
        }

        ctx.Ports.HidePalette();
        return ctx.Ports.OpenOnboardingAsync(ct);
    }
}

using Harbor.Ui.App.Composer;

namespace Harbor.Ui.App.State;

public abstract partial record HarborAppMsg
{
    /// <summary>Composer/prompt state transition (ADR-088 S7).</summary>
    public sealed record Composer(ComposerMsg Message) : HarborAppMsg;
}

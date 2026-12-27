using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Commands;

/// <summary>
///     Per-call state handed to a UI command handler (ADR-088 S1). The context is
///     renderer-neutral: commands write through <see cref="Writer" />, read through
///     <see cref="Reader" />, dispatch state through <see cref="Store" /> and reach
///     host actions through <see cref="Ports" />.
/// </summary>
/// <param name="Writer">Writes one line to the host surface.</param>
/// <param name="Reader">Prompts for one input line, or null when the host is non-interactive.</param>
/// <param name="Store">The UI state store.</param>
/// <param name="Ports">Host capability ports implemented by the renderer adapter.</param>
/// <param name="RawId">The canonical command id that was invoked.</param>
/// <param name="RawInput">The full raw command line, when one was typed.</param>
public sealed record CommandContext(
    Action<string> Writer,
    Func<string, Task<string>>? Reader,
    HarborUiStore Store,
    ICommandPorts Ports,
    string RawId = "",
    string? RawInput = null);

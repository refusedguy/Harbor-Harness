using CSharpFunctionalExtensions;
using Harbor.Abstractions.Permissions;
using Harbor.Terminal.Abstractions;
using Harbor.Ui.App.Dialogs;
using Harbor.Ui.App.State;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Mini one-line permission prompt for renderers without the CellForge frame
///     loop (<c>HARBOR_TUI=plain</c>, narrow terminals). The shared
///     <see cref="PermissionAskFlow" /> owns the description, mini-line and
///     fail-closed reply parsing; this adapter prints and reads one line.
/// </summary>
internal sealed class PlainPermissionAsker(ITuiRenderer renderer)
{
    public async Task<PermissionResponse> AskAsync(PermissionRequest request, CancellationToken ct)
    {
        string line = PermissionAskFlow.MiniLine(request, ProbeWidth(), mono: true);
        await renderer.WriteLineAsync(line).ConfigureAwait(false);

        var answer = await renderer.ReadLineAsync(PermissionAskFlow.PlainPrompt, ct).ConfigureAwait(false);
        return PermissionAskFlow.MapPlainReply(answer.GetValueOrDefault(string.Empty));
    }

    private static int ProbeWidth()
    {
        int width = PermissionMiniLine.DefaultMaxWidth;
        try
        {
            int probe = Console.WindowWidth;
            if (probe >= 40)
            {
                width = Math.Min(probe, 240);
            }
        }
        catch (IOException)
        {
            width = PermissionMiniLine.DefaultMaxWidth;
        }
        catch (UnauthorizedAccessException)
        {
            width = PermissionMiniLine.DefaultMaxWidth;
        }

        return width;
    }
}

namespace Harbor.App.Cli.Commands;

internal sealed class ReconnectStatusEventArgs(ReconnectStatus status) : EventArgs
{
    public ReconnectStatus Status { get; } = status;
}

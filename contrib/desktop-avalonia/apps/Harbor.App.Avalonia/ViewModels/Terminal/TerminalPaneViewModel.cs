using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Terminal;
using Harbor.Abstractions.Tools;
using Harbor.Ui.Framework.Services;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Avalonia.ViewModels.Terminal;

/// <summary>
///     One terminal pane. The child shell runs out-of-process inside a real
///     pseudo-terminal rooted at <see cref="WorkingDirectory" /> with the full
///     inherited environment; raw output is decoded incrementally (UTF-8 across
///     chunk boundaries is safe), ANSI control sequences are stripped, and the tail
///     is capped so every pane keeps an independent bounded history.
/// </summary>
/// <remarks>
///     <para>
///         <b>#672 — this type no longer forks anything.</b> It used to start the PTY
///         session straight from its constructor, which meant a real interactive
///         shell carrying the user's whole environment was launched outside the
///         <c>ITool</c>/<c>PermissionRuleset</c> seam, with no cancellation point and
///         nothing to fake under test. The launch now goes through
///         <see cref="ITerminalPaneLauncher" />, whose only registered implementation
///         consults the permission ruleset and refuses unless the launch is
///         permitted. A refusal is rendered into <see cref="OutputText" /> verbatim,
///         because a pane that silently does not open is indistinguishable from a
///         bug.
///     </para>
///     <para>
///         What is left in this class is presentation: decode, bound the buffer,
///         marshal onto the UI thread. The argv decision itself is
///         <see cref="TerminalPaneRequest.InteractiveShell" />, stated once in the
///         contract rather than re-spelled at every call site.
///     </para>
/// </remarks>
public sealed partial class TerminalPaneViewModel : ObservableObject, IDisposable
{
    private const int MaxBufferChars = 200_000;

    private readonly ITerminalPane? _pane;
    private readonly IDispatcherAdapter _dispatcher;
    private readonly ILogger _logger;
    private readonly StringBuilder _buffer = new();
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly ReadOnlyCollection<string> _commandHistory = [];
    private int _historyIndex = -1;

    [ObservableProperty]
    private string _outputText = string.Empty;

    [ObservableProperty]
    private string _inputText = string.Empty;

    [ObservableProperty]
    private string _title = "shell";

    /// <summary>Timestamped at construction — the directory the shell starts in.</summary>
    public string WorkingDirectory { get; }

    /// <summary>True once the child exited or the PTY closed.</summary>
    [ObservableProperty]
    private bool _isClosed;

    public TerminalPaneViewModel(
        IDispatcherAdapter dispatcher,
        ILogger<TerminalPaneViewModel> logger,
        ITerminalPaneLauncher launcher,
        string? workingDirectory = null,
        string? shell = null)
    {
        _dispatcher = dispatcher;
        _logger = logger;
        WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory;
        Title = ResolveShell(shell, Environment.GetEnvironmentVariable("SHELL"), OperatingSystem.IsWindows());

        Result<ITerminalPane> started =
            launcher.Launch(TerminalPaneRequest.InteractiveShell(WorkingDirectory, Title));

        // One branch for every refusal — unsupported platform, permission denial,
        // a bad shell path. To this ViewModel they are the same thing: no pane.
        //
        // Early return rather than a ternary on `started.Value`: the CFE0001 guard
        // cannot prove the value is only read on the success branch, and apps/ is
        // held to that guard at error severity (only tests/ are exempt).
        if (started.IsFailure)
        {
            IsClosed = true;
            OutputText = started.Error;
            TerminalPaneViewModelLog.PaneRefused(_logger, WorkingDirectory, Title, started.Error);
            return;
        }

        _pane = started.Value;
        _pane.OutputReceived += OnOutputReceived;
        _pane.OutputClosed += OnOutputClosed;
        TerminalPaneViewModelLog.PtyPaneStarted(_logger, Title, _pane.Pid, WorkingDirectory);
    }

    /// <summary>Resolve the shell executable: explicit override, then SHELL, then the platform default.</summary>
    internal static string ResolveShell(string? explicitShell, string? environmentShell, bool isWindows)
    {
        if (!string.IsNullOrWhiteSpace(explicitShell)) return explicitShell;
        if (!string.IsNullOrWhiteSpace(environmentShell)) return environmentShell;
        return isWindows ? "cmd.exe" : "/bin/sh";
    }

    /// <summary>Recent output history (bounded tail) — per-pane, never shared.</summary>
    public string History => OutputText;

    /// <summary>Recallable command history of this pane (empty in MVP — tty echo is the source of truth).</summary>
    public IReadOnlyList<string> CommandHistory => _commandHistory;

    /// <summary>Submit the input line to the shell (Enter).</summary>
    public void Submit()
    {
        if (_pane is null || IsClosed) return;
        string line = InputText;
        InputText = string.Empty;
        try
        {
            _pane.WriteLine(line);
        }
        catch (Exception ex)
        {
            TerminalPaneViewModelLog.PtyWriteFailed(_logger, ex, _pane.Pid);
        }
    }

    /// <summary>Recall the previous command into the input box (Up).</summary>
    public void HistoryPrevious()
    {
        if (_commandHistory.Count == 0) return;
        _historyIndex = Math.Max(0, _historyIndex - 1);
        InputText = _commandHistory[_historyIndex];
    }

    /// <summary>Recall the next command into the input box (Down).</summary>
    public void HistoryNext()
    {
        if (_commandHistory.Count == 0) return;
        _historyIndex = Math.Min(_commandHistory.Count, _historyIndex + 1);
        InputText = _historyIndex == _commandHistory.Count ? string.Empty : _commandHistory[_historyIndex];
    }

    private void OnOutputReceived(object? sender, TerminalOutputEventArgs e)
    {
        // Incremental decode: UTF-8 sequences can split across PTY chunks.
        char[] chars = new char[e.Data.Length];
        int charCount = _decoder.GetChars(e.Data, 0, e.Data.Length, chars, 0);
        string text = Ansi.StripControlSequences(new string(chars, 0, charCount));
        if (text.Length == 0) return;

        _dispatcher.Post(() =>
        {
            _buffer.Append(text);
            if (_buffer.Length > MaxBufferChars)
            {
                _buffer.Remove(0, _buffer.Length - MaxBufferChars);
            }

            OutputText = _buffer.ToString();
        });
    }

    private void OnOutputClosed(object? sender, EventArgs e)
        => _dispatcher.Post(() =>
        {
            IsClosed = true;
            _buffer.Append("\n[process exited]\n");
            OutputText = _buffer.ToString();
        });

    public void Dispose()
    {
        if (_pane is null) return;
        _pane.OutputReceived -= OnOutputReceived;
        _pane.OutputClosed -= OnOutputClosed;
        // ITerminalPane is IAsyncDisposable; sync dispose sites (window close, pane close)
        // start the teardown and observe faults — never an unobserved fire-and-forget.
        //
        // #569: this was already correct (hand-rolled ContinueWith + OnlyOnFaulted),
        // and it was the reason the guard has no exemptions to grant — but it is
        // now expressed through the shared helper so there is exactly ONE way to
        // observe a fire-and-forget in this shell, instead of two spellings that
        // a contributor has to choose between correctly.
        TaskFireAndForget.Forget(
            _pane.DisposeAsync().AsTask(),
            ex => TerminalPaneViewModelLog.PtyDisposeFailed(_logger, ex));
    }
}

/// <summary>Minimal ANSI/VT control-sequence stripper for plain-text pane output.</summary>
public static class Ansi
{
    /// <summary>Removes CSI/OSC sequences and other C0 control characters except \n, \r, \t.</summary>
    public static string StripControlSequences(string input)
    {
        if (input.IndexOf('\x1b') < 0 && input.IndexOf('\x7') < 0)
        {
            return Normalize(input);
        }

        var sb = new StringBuilder(input.Length);
        int i = 0;
        while (i < input.Length)
        {
            char c = input[i];
            if (c == '\x1b' && i + 1 < input.Length)
            {
                char next = input[i + 1];
                if (next == '[') // CSI: params + final byte 0x40–0x7E
                {
                    i += 2;
                    while (i < input.Length && (input[i] < '\x40' || input[i] > '\x7e')) i++;
                    i++; // consume final byte
                    continue;
                }

                if (next == ']') // OSC: terminated by BEL or ST
                {
                    int end = input.IndexOf('\x7', i + 2);
                    if (end < 0)
                    {
                        int st = input.IndexOf("\x1b\\", i + 2, StringComparison.Ordinal);
                        end = st < 0 ? input.Length : st + 1;
                    }

                    i = end + 1;
                    continue;
                }

                i += 2; // two-byte escapes (ESC 7, ESC 8, …)
                continue;
            }

            if (c == '\x7')
            {
                i++; // BEL
                continue;
            }

            sb.Append(c);
            i++;
        }

        return Normalize(sb.ToString());

        static string Normalize(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c is '\n' or '\r' or '\t' || (!char.IsControl(c) && c != '\x7f'))
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }
    }
}

/// <summary>
///     SG14: BCL <c>[LoggerMessage]</c> delegates for <see cref="TerminalPaneViewModel" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class TerminalPaneViewModelLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Terminal pane refused (cwd={Cwd}, shell={Shell}): {Reason}")]
    public static partial void PaneRefused(ILogger logger, string cwd, string shell, string reason);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "PTY pane started: {Shell} pid={Pid} cwd={Cwd}")]
    public static partial void PtyPaneStarted(ILogger logger, string shell, int pid, string cwd);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "PTY write failed (pid={Pid})")]
    public static partial void PtyWriteFailed(ILogger logger, Exception ex, int pid);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "PTY dispose failed")]
    public static partial void PtyDisposeFailed(ILogger logger, Exception ex);
}

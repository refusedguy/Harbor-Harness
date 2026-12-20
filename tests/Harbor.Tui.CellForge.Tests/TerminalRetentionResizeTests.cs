using System.Text;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Resize ghost proof beyond an ED2 substring assertion: a terminal model
/// keeps old rows on grow/shrink (copying its grid top-left, ignoring the
/// logical resize), then replays the bytes the session emitted. Old rows and
/// their glyphs must not survive the next frame.
/// </summary>
[NotInParallel("pty")]
public class TerminalRetentionResizeTests
{
    [Test]
    public async Task Resize_GrowAndShrink_TerminalRetainingOldRows_LeavesNoGhosts()
    {
        var backend = new RecordingBackend();
        var session = new ScreenSession(
            new AnsiWriter(backend, syncUpdates: false),
            30,
            8,
            null,
            ScreenSession.ScreenCapabilities.None);
        var terminal = new RetainingTerminal(30, 8);
        int writeIndex = 0;

        session.BeginFrame();
        session.PaintBuffer.SetText(0, 4, "OLDMIDDLE", CellStyle.Plain);
        session.PaintBuffer.SetText(0, 7, "OLDSTATUS", CellStyle.Plain);
        session.FlushFrame();
        FeedNew(terminal, backend, ref writeIndex);
        await Assert.That(terminal.Text()).Contains("OLDSTATUS");

        session.Resize(30, 12);
        terminal.Resize(30, 12);
        session.BeginFrame();
        session.PaintBuffer.SetText(0, 0, "NEWTOP", CellStyle.Plain);
        session.PaintBuffer.SetText(0, 11, "NEWSTATUS", CellStyle.Plain);
        session.FlushFrame();
        FeedNew(terminal, backend, ref writeIndex);

        string grown = terminal.Text();
        await Assert.That(grown).DoesNotContain("OLDMIDDLE");
        await Assert.That(grown).DoesNotContain("OLDSTATUS");
        await Assert.That(grown).Contains("NEWTOP");
        await Assert.That(grown).Contains("NEWSTATUS");

        session.BeginFrame();
        session.PaintBuffer.SetText(0, 7, "ROWSEVEN", CellStyle.Plain);
        session.FlushFrame();
        FeedNew(terminal, backend, ref writeIndex);

        session.Resize(30, 8);
        terminal.Resize(30, 8);
        session.BeginFrame();
        session.PaintBuffer.SetText(0, 0, "AFTERSHRINK", CellStyle.Plain);
        session.PaintBuffer.SetText(0, 7, "FINALSTATUS", CellStyle.Plain);
        session.FlushFrame();
        FeedNew(terminal, backend, ref writeIndex);

        string shrunk = terminal.Text();
        await Assert.That(shrunk).DoesNotContain("ROWSEVEN");
        await Assert.That(shrunk).DoesNotContain("NEWSTATUS");
        await Assert.That(shrunk).Contains("AFTERSHRINK");
        await Assert.That(shrunk).Contains("FINALSTATUS");
    }

    private static void FeedNew(RetainingTerminal terminal, RecordingBackend backend, ref int writeIndex)
    {
        while (writeIndex < backend.Writes.Count)
        {
            terminal.Feed(Encoding.UTF8.GetString(backend.Writes[writeIndex]));
            writeIndex++;
        }
    }

    /// <summary>Tiny ANSI screen that deliberately keeps old cells across resize.</summary>
    private sealed class RetainingTerminal
    {
        private int _cols;
        private int _rows;
        private char[,] _cells;
        private int _cursorX;
        private int _cursorY;

        public RetainingTerminal(int cols, int rows)
        {
            _cols = cols;
            _rows = rows;
            _cells = new char[rows, cols];
            Clear(' ');
        }

        public void Resize(int cols, int rows)
        {
            var next = new char[rows, cols];
            int copyRows = Math.Min(_rows, rows);
            int copyCols = Math.Min(_cols, cols);
            for (int y = 0; y < rows; y++)
            {
                for (int x = 0; x < cols; x++)
                {
                    next[y, x] = y < copyRows && x < copyCols ? _cells[y, x] : ' ';
                }
            }

            _cols = cols;
            _rows = rows;
            _cells = next;
            _cursorX = Math.Clamp(_cursorX, 0, Math.Max(0, cols - 1));
            _cursorY = Math.Clamp(_cursorY, 0, Math.Max(0, rows - 1));
        }

        public string Text()
        {
            var sb = new StringBuilder();
            for (int y = 0; y < _rows; y++)
            {
                for (int x = 0; x < _cols; x++)
                {
                    sb.Append(_cells[y, x]);
                }

                sb.Append('\n');
            }

            return sb.ToString();
        }

        public void Feed(string bytes)
        {
            int i = 0;
            while (i < bytes.Length)
            {
                char c = bytes[i];
                if (c == '\u001B')
                {
                    if (i + 1 < bytes.Length && bytes[i + 1] == '[')
                    {
                        int j = i + 2;
                        while (j < bytes.Length && (char.IsDigit(bytes[j]) || bytes[j] == ';' || bytes[j] == '?' || bytes[j] == ':'))
                        {
                            j++;
                        }

                        if (j >= bytes.Length)
                        {
                            return;
                        }

                        ApplyCsi(bytes.Substring(i + 2, j - (i + 2)), bytes[j]);
                        i = j + 1;
                        continue;
                    }

                    if (i + 1 < bytes.Length && bytes[i + 1] == ']')
                    {
                        int j = bytes.IndexOf('\u0007', i + 2);
                        if (j < 0)
                        {
                            return;
                        }

                        i = j + 1;
                        continue;
                    }

                    i += 2;
                    continue;
                }

                if (c == '\r')
                {
                    _cursorX = 0;
                    i++;
                    continue;
                }

                if (c == '\n')
                {
                    _cursorY = Math.Min(_rows - 1, _cursorY + 1);
                    i++;
                    continue;
                }

                if (c < ' ')
                {
                    i++;
                    continue;
                }

                Rune.DecodeFromUtf16(bytes.AsSpan(i), out Rune rune, out int size);
                int w = UnicodeWidth.Width(rune);
                if ((uint)_cursorY < (uint)_rows && (uint)_cursorX < (uint)_cols)
                {
                    _cells[_cursorY, _cursorX] = (char)rune.Value;
                    if (w == 2 && _cursorX + 1 < _cols)
                    {
                        _cells[_cursorY, _cursorX + 1] = ' ';
                    }
                }

                _cursorX += w;
                i += size;
            }
        }

        private void ApplyCsi(string parameters, char final)
        {
            if (final is 'H' or 'f')
            {
                string[] parts = parameters.Split(';');
                int row = parts.Length > 0 && int.TryParse(parts[0], out int r) ? r : 1;
                int col = parts.Length > 1 && int.TryParse(parts[1], out int c) ? c : 1;
                _cursorY = Math.Clamp(row - 1, 0, Math.Max(0, _rows - 1));
                _cursorX = Math.Clamp(col - 1, 0, Math.Max(0, _cols - 1));
            }
            else if (final == 'J')
            {
                int mode = parameters.Length == 0 ? 0 : int.Parse(parameters);
                if (mode == 2)
                {
                    Clear(' ');
                }
                else if (mode == 0 && (uint)_cursorY < (uint)_rows)
                {
                    for (int x = _cursorX; x < _cols; x++)
                    {
                        _cells[_cursorY, x] = ' ';
                    }

                    for (int y = _cursorY + 1; y < _rows; y++)
                    {
                        for (int x = 0; x < _cols; x++)
                        {
                            _cells[y, x] = ' ';
                        }
                    }
                }
            }
            else if (final == 'K')
            {
                int mode = parameters.Length == 0 ? 0 : int.Parse(parameters);
                if (mode == 2 && (uint)_cursorY < (uint)_rows)
                {
                    for (int x = 0; x < _cols; x++)
                    {
                        _cells[_cursorY, x] = ' ';
                    }
                }
            }
        }

        private void Clear(char value)
        {
            for (int y = 0; y < _rows; y++)
            {
                for (int x = 0; x < _cols; x++)
                {
                    _cells[y, x] = value;
                }
            }
        }
    }
}

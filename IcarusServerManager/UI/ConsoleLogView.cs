using IcarusServerManager.Models;
using IcarusServerManager.Services;
using System.Runtime.InteropServices;

namespace IcarusServerManager.UI;

internal static class ConsoleLogView
{
    private const int EmGetFirstVisibleLine = 0x00CE;
    private const int EmLineScroll = 0x00B6;

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    public static void FollowEnd(RichTextBox box)
    {
        box.Select(box.TextLength, 0);
        box.ScrollToCaret();
    }

    public static void Append(RichTextBox consoleTextbox, ManagerOptions managerOptions, string text, bool isGameProcessOutput)
    {
        var dark = managerOptions.Theme.Equals("Dark", StringComparison.OrdinalIgnoreCase);
        var defaultColor = consoleTextbox.ForeColor;
        var follow = managerOptions.AutoScrollConsole;
        var savedStart = follow ? 0 : consoleTextbox.SelectionStart;
        var savedLength = follow ? 0 : consoleTextbox.SelectionLength;
        var firstLine = follow ? 0 : SendMessage(consoleTextbox.Handle, EmGetFirstVisibleLine, 0, 0);
        var appended = false;

        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw;
            if (line.Length == 0)
            {
                continue;
            }

            if (!line.Equals("Initializing...", StringComparison.OrdinalIgnoreCase))
            {
                var kind = ConsoleLogFilter.Classify(line, isGameProcessOutput);
                if (!ConsoleLogFilter.ShouldDisplay(kind, managerOptions))
                {
                    continue;
                }
            }

            var color = ConsoleLogLineColorizer.ResolveLineColor(line, dark) ?? defaultColor;
            consoleTextbox.Select(consoleTextbox.TextLength, 0);
            consoleTextbox.SelectionColor = color;
            consoleTextbox.AppendText(line + Environment.NewLine);
            appended = true;
        }

        if (!appended)
        {
            return;
        }

        if (follow)
        {
            FollowEnd(consoleTextbox);
            return;
        }

        // Appending to a focused RichTextBox can scroll it even without ScrollToCaret.
        consoleTextbox.Select(savedStart, savedLength);
        var currentLine = SendMessage(consoleTextbox.Handle, EmGetFirstVisibleLine, 0, 0);
        SendMessage(consoleTextbox.Handle, EmLineScroll, 0, firstLine - currentLine);
    }
}

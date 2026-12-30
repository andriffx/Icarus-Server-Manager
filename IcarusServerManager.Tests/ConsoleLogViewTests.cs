using System.Drawing;
using System.Windows.Forms;
using IcarusServerManager.Models;
using IcarusServerManager.UI;
using Xunit;

namespace IcarusServerManager.Tests;

public sealed class ConsoleLogViewTests
{
    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 4)]
    [InlineData(false, 4)]
    public void Appending_lines_respects_follow_mode_even_with_old_caret_or_selection(bool follow, int selection)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var box = new RichTextBox { Text = "Initializing...", ReadOnly = true, Size = new Size(400, 150) };
                box.CreateControl();
                box.Select(0, selection);
                var options = new ManagerOptions { AutoScrollConsole = follow };
                var lines = string.Join("\n", Enumerable.Range(1, 100).Select(i => $"[INFO] {i}"));
                ConsoleLogView.Append(box, options, lines, false);
                Assert.Contains("[INFO] 100", box.Text);
                Assert.Equal(follow ? box.TextLength : 0, box.SelectionStart);
                Assert.Equal(follow ? 0 : selection, box.SelectionLength);
                var lastLine = box.Text.LastIndexOf("[INFO] 100", StringComparison.Ordinal);
                Assert.Equal(follow, box.ClientRectangle.Contains(box.GetPositionFromCharIndex(lastLine)));
                if (!follow)
                {
                    ConsoleLogView.FollowEnd(box);
                    Assert.True(box.ClientRectangle.Contains(box.GetPositionFromCharIndex(lastLine)));
                    Assert.Equal(box.TextLength, box.SelectionStart);
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(failure);
    }
}

using System.Runtime.InteropServices;
using IcarusServerManager.Models;

namespace IcarusServerManager.UI;

internal sealed class PlayersView : UserControl
{
    private readonly Label _count = Heading("playerCount");
    private readonly Label _historyTitle = Heading("historyTitle");
    private readonly DataGridView _online = CreateGrid("onlinePlayers", "Online players");
    private readonly DataGridView _history = CreateGrid("playerHistory", "Player activity");
    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 1000 };

    public PlayersView()
    {
        Dock = DockStyle.Fill;
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(12, 4, 12, 12),
            ColumnCount = 2, RowCount = 4
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 47));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 53));

        AddColumn(_online, "Player", "Player", 32);
        AddColumn(_online, "SteamId", "Steam ID", 26);
        AddColumn(_online, "Joined", "Joined (local)", 24);
        AddColumn(_online, "Duration", "Time online", 18);
        AddColumn(_history, "Time", "Time (local)", 21);
        AddColumn(_history, "Event", "Event", 17);
        AddColumn(_history, "Player", "Player", 24);
        AddColumn(_history, "SteamId", "Steam ID", 23);
        AddColumn(_history, "Duration", "Duration", 15);

        layout.Controls.Add(_count, 0, 0);
        layout.Controls.Add(CopyButton(_online, "copyOnlineId"), 1, 0);
        layout.Controls.Add(_online, 0, 1);
        layout.SetColumnSpan(_online, 2);
        layout.Controls.Add(_historyTitle, 0, 2);
        layout.Controls.Add(CopyButton(_history, "copyHistoryId"), 1, 2);
        layout.Controls.Add(_history, 0, 3);
        layout.SetColumnSpan(_history, 2);
        Controls.Add(layout);

        _clock.Tick += (_, _) => TickDurations(DateTimeOffset.UtcNow);
        VisibleChanged += (_, _) =>
        {
            _clock.Enabled = Visible;
            if (Visible) TickDurations(DateTimeOffset.UtcNow);
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _clock.Dispose();
        base.Dispose(disposing);
    }

    private static Label Heading(string name) => new()
    {
        Name = name, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
    };

    private static DataGridView CreateGrid(string name, string label) => new()
    {
        Name = name, AccessibleName = label, Dock = DockStyle.Fill,
        ReadOnly = true, MultiSelect = false, RowHeadersVisible = false,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        BorderStyle = BorderStyle.None, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None, EnableHeadersVisualStyles = false,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        ColumnHeadersHeight = 30, RowTemplate = { Height = 28 }
    };

    private static void AddColumn(DataGridView grid, string name, string title, int weight)
    {
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = name, HeaderText = title, FillWeight = weight,
            MinimumWidth = name == "SteamId" ? 155 : 100, SortMode = DataGridViewColumnSortMode.NotSortable
        });
    }

    private static Button CopyButton(DataGridView grid, string name)
    {
        var button = new Button
        {
            Name = name, AccessibleName = $"Copy Steam ID from {grid.AccessibleName}",
            Text = "Copy Steam ID", Width = 145, Height = 40, Enabled = false
        };
        string? SelectedId() => grid.CurrentRow?.Tag switch
        {
            PlayerSession session => session.SteamId,
            PlayerActivity activity => activity.Player.SteamId,
            _ => null
        };
        void UpdateButton()
        {
            if (button.IsDisposed || grid.IsDisposed) return;
            button.Enabled = SelectedId() != null;
            button.Text = "Copy Steam ID";
        }
        grid.CurrentCellChanged += (_, _) =>
        {
            // Disabling a focused button transfers focus back to the grid. Let WinForms
            // finish changing its current cell before that can happen.
            if (button.Focused) button.BeginInvoke(UpdateButton);
            else UpdateButton();
        };
        button.Click += (_, _) =>
        {
            if (SelectedId() is not { } id) return;
            try
            {
                Clipboard.SetText(id);
                button.Text = "ID copied";
            }
            catch (ExternalException)
            {
                button.Text = "Clipboard busy";
            }
        };
        return button;
    }

    public void ApplyPalette(bool dark)
    {
        foreach (var grid in new[] { _online, _history })
        {
            grid.BackgroundColor = dark ? Color.FromArgb(33, 35, 42) : Color.White;
            grid.GridColor = dark ? Color.FromArgb(55, 59, 71) : Color.FromArgb(223, 228, 236);
            grid.DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = grid.BackgroundColor, ForeColor = ForeColor, Padding = new Padding(6, 0, 4, 0),
                SelectionBackColor = dark ? Color.FromArgb(39, 73, 105) : Color.FromArgb(215, 234, 255),
                SelectionForeColor = ForeColor
            };
            var heading = dark ? Color.FromArgb(49, 53, 64) : Color.FromArgb(229, 236, 245);
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle(grid.DefaultCellStyle)
            {
                BackColor = heading, SelectionBackColor = heading
            };
        }
    }

    public void Render(IReadOnlyList<PlayerSession> online, IReadOnlyList<PlayerActivity> history, int capacity, bool running)
    {
        _count.Text = $"Players online   {online.Count}/{capacity}    ·    " +
            (!running ? "Server offline" : online.Count == 0 ? "Waiting for joins" : "Live from server output");
        _historyTitle.Text = "Join and leave history    ·    Last 500 events since manager startup";
        var selected = _online.CurrentRow?.Tag;
        _online.Rows.Clear();
        foreach (var player in online)
        {
            var row = new DataGridViewRow { Tag = player };
            row.CreateCells(_online, player.Name, player.SteamId ?? "—", LocalTime(player.JoinedAt), "");
            _online.Rows.Add(row);
            if (_online.Rows.Count == 1 || Equals(player, selected)) _online.CurrentCell = row.Cells[0];
        }
        TickDurations(DateTimeOffset.UtcNow);

        // Keep the selected event stable while the operator reviews older entries.
        var reviewing = _history.CurrentRow is { Index: > 0 } current ? current.Tag : null;
        _history.Rows.Clear();
        var rows = history.Select(activity =>
        {
            var row = new DataGridViewRow { Tag = activity };
            var label = activity.Kind == PlayerActivityKind.ServerStopped ? "Server stopped" : activity.Kind.ToString();
            row.CreateCells(_history, LocalTime(activity.Time), label, activity.Player.Name,
                activity.Player.SteamId ?? "—", activity.Duration is { } elapsed ? FormatDuration(elapsed) : "—");
            return row;
        }).ToArray();
        if (rows.Length > 0)
        {
            _history.Rows.AddRange(rows);
            var target = Array.FindIndex(rows, row => ReferenceEquals(row.Tag, reviewing));
            _history.CurrentCell = rows[Math.Max(0, target)].Cells[0];
        }
    }

    public void TickDurations(DateTimeOffset now)
    {
        foreach (DataGridViewRow row in _online.Rows)
        {
            var player = (PlayerSession)row.Tag!;
            row.Cells["Duration"].Value = FormatDuration(player.DurationAt(now));
        }
    }

    private static string LocalTime(DateTimeOffset time) => time.ToLocalTime().ToString("dd MMM HH:mm:ss");
    private static string FormatDuration(TimeSpan time) => $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
}

using System.Windows.Forms;
using IcarusServerManager.Models;
using IcarusServerManager.UI;
using Xunit;

namespace IcarusServerManager.Tests;

public sealed class PlayersViewTests
{
    [Fact]
    public void Roster_shows_slots_updates_duration_and_only_offers_copy_for_valid_steam_ids()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var view = new PlayersView();
                var now = DateTimeOffset.UtcNow;
                var known = new PlayerSession("Ada", "76561190000000001", now);
                var unknown = new PlayerSession("Bob", null, now);
                view.Render([known, unknown], [], 6, true);
                T Find<T>(string name) where T : Control => (T)Assert.Single(view.Controls.Find(name, true));
                var live = Find<DataGridView>("onlinePlayers");
                var copy = Find<Button>("copyOnlineId");
                Assert.Contains("2/6", Find<Label>("playerCount").Text);
                Assert.Equal(2, live.Rows.Count);
                Assert.Equal("76561190000000001", live.Rows[0].Cells["SteamId"].Value);
                Assert.True(copy.Enabled);
                live.CurrentCell = live.Rows[1].Cells[0];
                Assert.False(copy.Enabled);
                view.TickDurations(now.AddHours(25).AddSeconds(32));
                Assert.Equal("25:00:32", live.Rows[0].Cells["Duration"].Value);
                Assert.Equal("Bob", live.CurrentRow!.Cells[0].Value);
                view.Render([], [new PlayerActivity(known, PlayerActivityKind.Left, now.AddSeconds(15))], 6, false);
                Assert.Empty(live.Rows.Cast<DataGridViewRow>());
                Assert.False(copy.Enabled);
                var history = Find<DataGridView>("playerHistory");
                Assert.Equal("Left", history.Rows[0].Cells["Event"].Value);
                Assert.Equal("00:00:15", history.Rows[0].Cells["Duration"].Value);
                Assert.True(Find<Button>("copyHistoryId").Enabled);
                var previous = (PlayerActivity)history.Rows[0].Tag!;
                var other = new PlayerActivity(unknown, PlayerActivityKind.Joined, now.AddSeconds(18));
                view.Render([unknown], [other, previous], 6, true);
                history.CurrentCell = history.Rows[1].Cells[0];
                view.Render([], [new PlayerActivity(unknown, PlayerActivityKind.Left, now.AddSeconds(21)), other, previous], 6, true);
                Assert.Same(previous, history.CurrentRow!.Tag);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(failure);
    }
}

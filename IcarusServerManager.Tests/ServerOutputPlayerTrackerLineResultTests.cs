using IcarusServerManager.Models;
using IcarusServerManager.Services;
using Xunit;

namespace IcarusServerManager.Tests;

public sealed class ServerOutputPlayerTrackerLineResultTests
{
    private const string Join = "LogConnectedPlayers: Display: AddConnectedPlayer - UserId: 76561190000000001 | PlayerName: Ada";

    [Fact]
    public void Late_id_preserves_join_time_and_leave_records_duration_without_a_save()
    {
        var tracker = new ServerOutputPlayerTracker();
        var start = DateTimeOffset.Parse("2026-01-01T12:00:00Z");
        tracker.ProcessLogLine("Player 'Ada' joined", start);
        Assert.Null(Assert.Single(tracker.Online).SteamId);
        tracker.ProcessLogLine(Join, start.AddMinutes(1));
        var player = Assert.Single(tracker.Online);
        Assert.Equal(start, player.JoinedAt);
        Assert.Equal("76561190000000001", player.SteamId);
        tracker.ProcessLogLine("Player 'Ada' left the session", start.AddMinutes(6));
        Assert.Empty(tracker.Online);
        Assert.Equal(2, tracker.History.Count);
        Assert.Equal(PlayerActivityKind.Left, tracker.History[0].Kind);
        Assert.Equal(TimeSpan.FromMinutes(6), tracker.History[0].Duration);
        Assert.Equal(player.SteamId, tracker.History[1].Player.SteamId);
    }

    [Fact]
    public void Steam_id_first_seen_on_leave_is_available_for_both_history_rows()
    {
        var tracker = new ServerOutputPlayerTracker();
        tracker.ProcessLogLine("Player 'Ada' joined");
        tracker.ProcessLogLine(Join.Replace("AddConnectedPlayer", "RemoveConnectedPlayer"));
        Assert.Equal(2, tracker.History.Count);
        Assert.All(tracker.History, e => Assert.Equal("76561190000000001", e.Player.SteamId));
    }

    [Fact]
    public void Server_exit_ends_sessions_once_and_keeps_history_on_reconnect()
    {
        var tracker = new ServerOutputPlayerTracker();
        tracker.ProcessLogLine(Join);
        tracker.Clear();
        tracker.Clear();
        Assert.Empty(tracker.Online);
        tracker.ProcessLogLine(Join);
        Assert.Single(tracker.Online);
        Assert.Equal(new[] { PlayerActivityKind.Joined, PlayerActivityKind.ServerStopped, PlayerActivityKind.Joined },
            tracker.History.Select(e => e.Kind));
    }

    [Fact]
    public void Duplicate_leaves_and_non_steam_ids_are_safe()
    {
        var tracker = new ServerOutputPlayerTracker();
        tracker.ProcessLogLine(Join.Replace("76561190000000001", "12"));
        Assert.Null(Assert.Single(tracker.Online).SteamId);
        tracker.ProcessLogLine("Player 'Ada' left the session");
        tracker.ProcessLogLine("Player 'Ada' left the session");
        Assert.Equal(2, tracker.History.Count);
    }

    [Fact]
    public void History_retains_latest_500_events_without_losing_live_roster()
    {
        var tracker = new ServerOutputPlayerTracker();
        for (int i = 0; i < 260; i++)
        {
            tracker.ProcessLogLine(Join);
            tracker.ProcessLogLine("Player 'Ada' left the session");
        }
        tracker.ProcessLogLine("Player 'Bob' joined");
        Assert.Equal(500, tracker.History.Count);
        Assert.Equal("Bob", tracker.History[0].Player.Name);
        Assert.Equal("Bob", Assert.Single(tracker.Online).Name);
    }

    [Fact]
    public void Repeated_join_does_not_send_duplicate_notifications()
    {
        var tracker = new ServerOutputPlayerTracker();
        tracker.ProcessLogLine(Join);
        Assert.Equal(PlayerLogHintKind.None, tracker.ProcessLogLine(Join).Kind);
        Assert.Single(tracker.HintNames);
    }

    [Fact]
    public void Distinct_ids_with_identical_names_are_independent_and_id_only_leave_works()
    {
        var tracker = new ServerOutputPlayerTracker();
        tracker.ProcessLogLine(Join);
        tracker.ProcessLogLine(Join.Replace("00001", "00002"));
        Assert.Equal(2, tracker.HintNames.Count);
        var left = tracker.ProcessLogLine("LogConnectedPlayers: RemoveConnectedPlayer - UserId: 76561190000000001");
        Assert.Equal("Ada", left.PlayerName);
        Assert.Single(tracker.HintNames);
    }

    [Fact]
    public void Unrelated_chat_does_not_change_the_roster()
    {
        var tracker = new ServerOutputPlayerTracker();
        tracker.ProcessLogLine(Join);
        tracker.ProcessLogLine("LogChat: Bob says Player 'Ada' left the game");
        Assert.Single(tracker.HintNames);
    }

    [Fact]
    public void ProcessLogLine_ReturnsJoined_WhenDoubleQuotedName()
    {
        var t = new ServerOutputPlayerTracker();
        var r = t.ProcessLogLine("Player \"Ada\" joined the session.");
        Assert.Equal(PlayerLogHintKind.Joined, r.Kind);
        Assert.Equal("Ada", r.PlayerName);
        Assert.Contains("Ada", t.HintNames, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProcessLogLine_ReturnsJoined_WhenSingleQuotedName()
    {
        var t = new ServerOutputPlayerTracker();
        var r = t.ProcessLogLine("login: 'BobSmith' connected");
        Assert.Equal(PlayerLogHintKind.Joined, r.Kind);
        Assert.Equal("BobSmith", r.PlayerName);
    }

    [Fact]
    public void ProcessLogLine_ReturnsLeft_WhenQuotedName()
    {
        var t = new ServerOutputPlayerTracker();
        t.ProcessLogLine("Player \"Ada\" joined.");
        var r = t.ProcessLogLine("Player \"Ada\" left the game.");
        Assert.Equal(PlayerLogHintKind.Left, r.Kind);
        Assert.Equal("Ada", r.PlayerName);
        Assert.DoesNotContain("Ada", t.HintNames, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProcessLogLine_ReturnsNone_WhenJoinWithoutExtractableName()
    {
        var t = new ServerOutputPlayerTracker();
        var r = t.ProcessLogLine("someone joined but no quotes here");
        Assert.Equal(PlayerLogHintKind.None, r.Kind);
        Assert.Null(r.PlayerName);
        Assert.Empty(t.HintNames);
    }

    [Fact]
    public void Clear_RemovesAllHints()
    {
        var t = new ServerOutputPlayerTracker();
        t.ProcessLogLine("join 'ValidNameHere'");
        t.Clear();
        Assert.Empty(t.HintNames);
    }

    [Fact]
    public void ProcessLogLine_Icarus_AddConnectedPlayer_ParsesPlayerNamePipe()
    {
        var t = new ServerOutputPlayerTracker();
        var line =
            "LogConnectedPlayers: Display: AddConnectedPlayer - UserId: 76561190000000001 | PlayerName: Test Player One";
        var r = t.ProcessLogLine(line);
        Assert.Equal(PlayerLogHintKind.Joined, r.Kind);
        Assert.Equal("Test Player One", r.PlayerName);
        Assert.Contains("Test Player One", t.HintNames, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProcessLogLine_Icarus_AddConnected_WithManagerPrefix_StillJoins()
    {
        var t = new ServerOutputPlayerTracker();
        var line =
            "[2026-04-15 15:43:31] [INFO] LogConnectedPlayers: Display: AddConnectedPlayer - UserId: 1 | PlayerName: Ada";
        var r = t.ProcessLogLine(line);
        Assert.Equal(PlayerLogHintKind.Joined, r.Kind);
        Assert.Equal("Ada", r.PlayerName);
    }

    [Fact]
    public void ProcessLogLine_Icarus_Finalise_DoesNotDuplicateJoin_WhenAddAlreadySeen()
    {
        var t = new ServerOutputPlayerTracker();
        t.ProcessLogLine("LogConnectedPlayers: Display: AddConnectedPlayer - UserId: 1 | PlayerName: Bob");
        var r = t.ProcessLogLine(
            "LogConnectedPlayers: Display: FinaliseConnectedPlayerInitialisation - PlayerName: Bob");
        Assert.Equal(PlayerLogHintKind.None, r.Kind);
        Assert.Single(t.HintNames);
    }

    [Fact]
    public void ProcessLogLine_Icarus_RemoveConnectedPlayer_Leaves()
    {
        var t = new ServerOutputPlayerTracker();
        t.ProcessLogLine("LogConnectedPlayers: Display: AddConnectedPlayer - UserId: 1 | PlayerName: Ada");
        var r = t.ProcessLogLine("LogConnectedPlayers: Display: RemoveConnectedPlayer - UserId: 1 | PlayerName: Ada");
        Assert.Equal(PlayerLogHintKind.Left, r.Kind);
        Assert.Equal("Ada", r.PlayerName);
        Assert.Empty(t.HintNames);
    }
}

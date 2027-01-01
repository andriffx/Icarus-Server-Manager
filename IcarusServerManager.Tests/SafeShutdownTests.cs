using IcarusServerManager.Services;
using Xunit;

namespace IcarusServerManager.Tests;

public sealed class SafeShutdownTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    private string World => Path.Combine(_dir.FullName, "Vantage point.json");
    private string Backups => Path.Combine(_dir.FullName, "backups");
    private const string Active = "[2026.12.30-15.18.20:391][  0]LogLocalSessionSubsystem: Display: SetActiveProspectSaveState - ProspectID: Vantage point";
    private const string Lobby = "LogLocalSessionSubsystem: Display: ResetActiveProspect - ProspectID: NULL | ProspectDTKey: NULL";
    private const string Original = """{"ProspectInfo":{"ProspectID":"Vantage point"},"ProspectBlob":{"BinaryBlob":"QUJD","DataLength":3}}""";
    private const string Saved = """{"ProspectInfo":{"ProspectID":"Vantage point"},"ProspectBlob":{"BinaryBlob":"REVG","DataLength":3}}""";

    private SaveSession Running()
    {
        File.WriteAllText(World, Original);
        File.SetLastWriteTimeUtc(World, DateTime.UtcNow.AddMinutes(-10));
        var session = new SaveSession(_dir.FullName, "Previous", true);
        session.Observe(Lobby);
        session.Observe(Active);
        return session;
    }

    [Fact]
    public async Task Active_world_requires_changed_stable_save_and_exact_backup()
    {
        var session = Running();
        Assert.Equal(World, session.Current.Path);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var waiting = session.VerifyAsync(Backups, deadline.Token);
        await Task.Delay(150);
        File.WriteAllText(Path.Combine(_dir.FullName, "Previous.json"), Saved);
        File.WriteAllText(World, Original);
        await Task.Delay(850);
        Assert.False(waiting.IsCompleted);
        File.WriteAllText(World, Saved);
        var result = await waiting;
        Assert.Equal(Saved, File.ReadAllText(result.BackupPath!));
        Assert.True(session.StillCurrent(result));
        File.WriteAllText(World, "broken");
        Assert.False(session.StillCurrent(result));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("""{"ProspectInfo":{"ProspectID":"Other"},"ProspectBlob":{"BinaryBlob":"QUJD"}}""")]
    [InlineData("""{"ProspectInfo":{"ProspectID":"Vantage point"},"ProspectBlob":{"BinaryBlob":"QUJD","DataLength":40}}""")]
    public async Task Partial_or_wrong_save_does_not_authorize_shutdown(string invalid)
    {
        var session = Running();
        using var timeout = new CancellationTokenSource(1300);
        var task = session.VerifyAsync(Backups, timeout.Token);
        await Task.Delay(100);
        File.WriteAllText(World, invalid);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.False(Directory.Exists(Backups));
    }

    [Fact]
    public async Task Lobby_after_save_can_close_without_a_second_autosave()
    {
        var session = Running();
        File.WriteAllText(World, Saved);
        session.Observe(Lobby);
        using var deadline = new CancellationTokenSource(4000);
        var result = await session.VerifyAsync(Backups, deadline.Token);
        Assert.Equal(Saved, File.ReadAllText(result.BackupPath!));
        session.Observe(Active);
        Assert.False(session.StillCurrent(result));
    }

    [Fact]
    public async Task Reset_does_not_turn_a_stale_save_into_a_verified_one()
    {
        var session = Running();
        session.Observe(Lobby);
        using var timeout = new CancellationTokenSource(1000);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.VerifyAsync(Backups, timeout.Token));
    }

    [Fact]
    public async Task Changing_world_during_verification_cancels_the_request()
    {
        var session = Running();
        using var timeout = new CancellationTokenSource(4000);
        var task = session.VerifyAsync(Backups, timeout.Token);
        session.Observe(Active.Replace("Vantage point", "Other"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => task);
        Assert.False(Directory.Exists(Backups));
    }

    [Fact]
    public async Task Unrelated_later_write_is_not_proof_of_a_lobby_save()
    {
        var session = Running();
        session.Observe(Lobby);
        File.WriteAllText(World, Saved);
        File.SetLastWriteTimeUtc(World, DateTime.UtcNow.AddMinutes(2));
        using var timeout = new CancellationTokenSource(1400);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.VerifyAsync(Backups, timeout.Token));
    }

    [Fact]
    public void Last_world_view_can_read_while_game_has_file_open_for_writing()
    {
        Running();
        using var writer = File.Open(World, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        Assert.Equal("Vantage point", ProspectSummaryReader.Read(World).ProspectId);
    }

    [Fact]
    public async Task Backup_failure_blocks_shutdown()
    {
        var session = Running();
        File.WriteAllText(World, Saved);
        session.Observe(Lobby);
        File.WriteAllText(Backups, "not a folder");
        using var timeout = new CancellationTokenSource(4000);
        await Assert.ThrowsAsync<IOException>(() => session.VerifyAsync(Backups, timeout.Token));
    }

    [Fact]
    public async Task Startup_resets_do_not_count_as_lobby_when_loading_a_world()
    {
        var session = new SaveSession(_dir.FullName, "Vantage point", true);
        session.Observe(Lobby);
        session.Observe(Lobby);
        using var timeout = new CancellationTokenSource(1100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.VerifyAsync(Backups, timeout.Token));
    }

    [Fact]
    public async Task Explicit_empty_lobby_has_no_world_to_backup()
    {
        var session = new SaveSession(_dir.FullName, "", false);
        session.Observe(Lobby);
        using var timeout = new CancellationTokenSource(5000);
        var result = await session.VerifyAsync(Backups, timeout.Token);
        Assert.Null(result.BackupPath);
        session.Observe(Active);
        Assert.False(session.StillCurrent(result));
    }

    [Fact]
    public void Invalid_name_and_chat_cannot_redirect_verification()
    {
        var session = Running();
        session.Observe("Chat: " + Lobby);
        Assert.Null(session.Current.LobbyUtc);
        session.Observe(Active.Replace("Vantage point", @"..\outside"));
        Assert.Null(session.Current.Path);
    }

    public void Dispose() => _dir.Delete(true);
}

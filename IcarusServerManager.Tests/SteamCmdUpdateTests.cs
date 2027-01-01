using IcarusServerManager.Services;
using System.IO.Compression;
using Xunit;

namespace IcarusServerManager.Tests;

public sealed class SteamCmdUpdateTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private string Backups => Path.Combine(_root.FullName, "backups");
    private string World => Path.Combine(_root.FullName, "Vantage point.json");

    [Fact]
    public void Force_directory_precedes_login_and_paths_remain_one_argument()
    {
        var dir = Path.Combine(_root.FullName, "Server Games") + Path.DirectorySeparatorChar;
        var info = SteamCmdUpdate.StartInfo(_root.FullName, dir);
        Assert.Equal(Path.Combine(_root.FullName, "steamcmd", "steamcmd.exe"), info.FileName);
        Assert.Equal(Path.GetDirectoryName(info.FileName), info.WorkingDirectory);
        Assert.Equal(new[] { "+force_install_dir", Path.TrimEndingDirectorySeparator(dir), "+login",
            "anonymous", "+app_update", "2089300", "validate", "+quit" }, info.ArgumentList);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(0)]
    public void Reported_failure_keeps_app_state_even_if_process_exits_cleanly(int code)
    {
        var output = new SteamCmdUpdate();
        output.Observe("Error! App '2089300' state is 0x6 after update job.");
        output.Observe("[----] Update complete, launching...");
        var error = output.Failure(code, "server.exe");
        Assert.Contains("0x6", error);
        Assert.Contains($"code {code}", error);
        Assert.True(output.CanRetry(1));
        Assert.True(output.CanRetry(2));
        Assert.False(output.CanRetry(3));
    }

    [Theory]
    [InlineData("Please use force_install_dir before logon!")]
    [InlineData("ERROR! Failed to install app '2089300' (Disk write failure)")]
    [InlineData("ERROR! Failed to install app '2089300' (Not enough disk space)")]
    public void Persistent_failures_are_not_retried(string line)
    {
        var output = new SteamCmdUpdate();
        output.Observe(line);
        output.Observe("Error! App '2089300' state is 0x6 after update job.");
        Assert.Contains(line, output.Failure(8, "server.exe"));
        Assert.False(output.CanRetry(1));
    }

    [Fact]
    public void Old_executable_alone_is_not_proof_that_update_succeeded()
    {
        var output = new SteamCmdUpdate();
        var exe = Path.Combine(_root.FullName, "server.exe");
        File.WriteAllText(exe, "old");
        output.Observe("Success! App '123' fully installed.");
        Assert.NotNull(output.Failure(0, exe));
        output.Observe("Success! App '2089300' already up to date.");
        Assert.Null(output.Failure(0, exe));
        Assert.NotNull(output.Failure(7, exe));
        File.Delete(exe);
        Assert.Contains(exe, output.Failure(0, exe));
    }

    [Fact]
    public void Fresh_install_needs_no_backup_and_existing_saves_are_preserved()
    {
        Assert.Null(SteamCmdUpdate.Backup(Path.Combine(_root.FullName, "missing"), Backups));
        Assert.Null(SteamCmdUpdate.Backup(_root.FullName, Backups));
        File.WriteAllText(World, "before");
        File.WriteAllText(World + ".backup1", "rotation");
        File.WriteAllText(Path.Combine(_root.FullName, "other.txt"), "skip");
        var path = SteamCmdUpdate.Backup(_root.FullName, Backups);
        File.WriteAllText(World, "after");
        Assert.NotEqual(path, SteamCmdUpdate.Backup(_root.FullName, Backups));
        using var zip = ZipFile.OpenRead(path!);
        Assert.Equal(2, zip.Entries.Count);
        using var main = new StreamReader(zip.GetEntry("Vantage point.json")!.Open());
        using var rotation = new StreamReader(zip.GetEntry("Vantage point.json.backup1")!.Open());
        Assert.Equal("before", main.ReadToEnd());
        Assert.Equal("rotation", rotation.ReadToEnd());
    }

    [Fact]
    public void Locked_save_aborts_backup_and_leaves_no_partial_file()
    {
        using var locked = File.Open(World, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Assert.ThrowsAny<IOException>(() => SteamCmdUpdate.Backup(_root.FullName, Backups));
        Assert.Empty(Directory.GetFiles(Backups));
    }

    public void Dispose() => _root.Delete(true);
}

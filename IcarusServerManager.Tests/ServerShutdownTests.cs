using System.Diagnostics;
using IcarusServerManager.Services;
using Xunit;

namespace IcarusServerManager.Tests;

public sealed class ServerShutdownTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stdin_fallback_leaves_time_to_finish_saving_even_with_short_timeout(bool signalAccepted)
    {
        using var child = await StartChildAsync(
            "if ([Console]::ReadLine() -ne 'quit') { exit 2 }; " +
            "Start-Sleep -Milliseconds 300; [Console]::WriteLine('saved')");

        var exited = await ServerShutdown.RequestAsync(child, TimeSpan.FromSeconds(3),
            _ => signalAccepted, new Logger(_folder.FullName));

        Assert.True(exited);
        Assert.Equal("saved", await child.StandardOutput.ReadLineAsync());
        Assert.Equal(0, child.ExitCode);
    }

    [Fact]
    public async Task Timeout_leaves_the_original_process_alive_until_it_finishes()
    {
        using var child = await StartChildAsync(
            "do { $line = [Console]::ReadLine(); if ($null -eq $line) { exit 2 } } until ($line -eq 'finish'); " +
            "[Console]::WriteLine('saved')");

        var exited = await ServerShutdown.RequestAsync(child, TimeSpan.FromMilliseconds(400),
            null, new Logger(_folder.FullName));

        Assert.False(exited);
        Assert.False(child.HasExited);
        await child.StandardInput.WriteLineAsync("finish");
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("saved", await child.StandardOutput.ReadLineAsync());
    }

    private static async Task<Process> StartChildAsync(string script)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,
            @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", "[Console]::WriteLine('ready'); " + script }
        };
        var process = Process.Start(info)!;
        Assert.Equal("ready", await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
        return process;
    }

    public void Dispose() => _folder.Delete(recursive: true);
}

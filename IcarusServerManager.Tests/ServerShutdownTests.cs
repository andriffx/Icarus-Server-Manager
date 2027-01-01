using System.Diagnostics;
using IcarusServerManager.Services;
using Xunit;

namespace IcarusServerManager.Tests;

public sealed class ServerShutdownTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();

    [Fact]
    public async Task Missing_console_requests_normal_window_close_and_waits_for_save()
    {
        using var child = await StartChildAsync(
            "Add-Type -AssemblyName System.Windows.Forms; " +
            "$form = New-Object System.Windows.Forms.Form; $form.StartPosition='Manual'; " +
            "$form.Left=-10000; $form.Top=-10000; $form.Opacity=0; " +
            "$form.Add_Shown({[Console]::WriteLine('window ready')}); " +
            "$form.Add_FormClosing({ Start-Sleep -Milliseconds 250; [Console]::WriteLine('saved') }); " +
            "[System.Windows.Forms.Application]::Run($form)");
        try
        {
            Assert.Equal("window ready", await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.NotEqual(IntPtr.Zero, child.MainWindowHandle);
            Assert.True(await ServerShutdown.RequestAsync(child, TimeSpan.FromSeconds(4),
                _ => false, new Logger(_folder.FullName)));
            Assert.Equal("saved", await child.StandardOutput.ReadLineAsync());
            Assert.Equal(0, child.ExitCode);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync();
        }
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

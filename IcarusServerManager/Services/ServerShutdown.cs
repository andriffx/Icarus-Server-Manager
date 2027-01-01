using System.Diagnostics;

namespace IcarusServerManager.Services;

internal static class ServerShutdown
{
    // Only request exit. The caller retains the process on timeout, including during a restart.
    public static async Task<bool> RequestAsync(
        Process process, TimeSpan timeout, Func<int, bool>? sendCtrlC, Logger logger)
    {
        if (process.HasExited)
        {
            return true;
        }

        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            var sent = sendCtrlC?.Invoke(process.Id) == true;
            if (sent)
            {
                logger.Info("Sent Ctrl+C. Waiting for server exit.");
            }
            else if (!process.HasExited)
            {
                process.Refresh();
                logger.Info(process.CloseMainWindow()
                    ? "Requested server window close (WM_CLOSE). Waiting for server exit."
                    : "No server main window accepted WM_CLOSE. Waiting without forcing exit.");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (process.HasExited) return true;
            logger.Warn($"Shutdown request failed: {ex.Message}");
        }

        return await WaitForExitAsync(process, deadline.Token);
    }

    private static async Task<bool> WaitForExitAsync(Process process, CancellationToken token)
    {
        try
        {
            await process.WaitForExitAsync(token);
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return process.HasExited;
        }
    }
}

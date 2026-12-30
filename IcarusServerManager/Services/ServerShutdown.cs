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
        var sent = false;
        if (sendCtrlC != null)
        {
            try
            {
                sent = sendCtrlC(process.Id);
            }
            catch (Exception ex)
            {
                logger.Warn($"Ctrl+C delivery failed: {ex.Message}");
            }
        }

        if (sent)
        {
            logger.Info("Sent Ctrl+C. Waiting for the server to save and exit.");
            // Reserve at least half of a short timeout for servers that only read stdin.
            using var firstPhase = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            firstPhase.CancelAfter(TimeSpan.FromSeconds(Math.Min(45, timeout.TotalSeconds / 2)));
            if (await WaitForExitAsync(process, firstPhase.Token))
            {
                return true;
            }
        }

        if (!process.HasExited && !deadline.IsCancellationRequested && process.StartInfo.RedirectStandardInput)
        {
            try
            {
                await process.StandardInput.WriteLineAsync("quit".AsMemory(), deadline.Token);
                await process.StandardInput.WriteLineAsync("exit".AsMemory(), deadline.Token);
                await process.StandardInput.FlushAsync(deadline.Token);
                logger.Info("Sent quit/exit on stdin. Waiting for the server to exit.");
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
            {
                logger.Warn($"Stdin shutdown commands failed: {ex.Message}");
            }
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

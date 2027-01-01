using System.Runtime.InteropServices;

namespace IcarusServerManager.Services;

/// <summary>
/// Sends a Ctrl+C to another process's console (common graceful shutdown for UE / dedicated servers).
/// </summary>
internal static class WindowsConsoleShutdown
{
    private const uint CtrlCEvent = 0;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeConsole();

    // A WinExe normally has no console. When hosted by dotnet.exe it can inherit one.
    // Detach before launch so the server cannot inherit the caller's terminal.
    public static void DetachBeforeLaunch() => _ = FreeConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetConsoleProcessList([Out] uint[] processList, uint count);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(ConsoleCtrlDelegate? handler, bool add);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GenerateConsoleCtrlEvent(uint dwCtrlEvent, uint dwProcessGroupId);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate bool ConsoleCtrlDelegate(uint ctrlType);

    private static bool IgnoreCtrl(uint _) => true;

    public static bool TrySendCtrlC(int processId, Logger logger) => UsePrivateConsole(processId, logger, true);

    public static bool CheckConsole(int processId, Logger logger) => UsePrivateConsole(processId, logger, false);

    private static bool UsePrivateConsole(int processId, Logger logger, bool send)
    {
        var action = send ? "Ctrl+C" : "Console check";
        bool Failed(string operation)
        {
            var code = Marshal.GetLastWin32Error();
            logger.Warn($"{action} failed for PID {processId} at {operation} (Win32 {code}): {new System.ComponentModel.Win32Exception(code).Message}");
            return false;
        }

        var ignore = new ConsoleCtrlDelegate(IgnoreCtrl);
        var attached = false;
        var handlerInstalled = false;

        try
        {
            if (!AttachConsole((uint)processId))
            {
                return Failed(nameof(AttachConsole));
            }

            attached = true;

            // CTRL_C_EVENT broadcasts to every attached process. Never signal a shared terminal.
            var members = new uint[2];
            var count = GetConsoleProcessList(members, (uint)members.Length);
            if (count == 0)
            {
                return Failed(nameof(GetConsoleProcessList));
            }

            if (count != 2 || !members.Contains((uint)processId) || !members.Contains((uint)Environment.ProcessId))
            {
                logger.Warn($"Skipped {action} for PID {processId}: the console is not private to this server.");
                return false;
            }

            if (!send) return true;

            if (!SetConsoleCtrlHandler(ignore, true))
            {
                return Failed(nameof(SetConsoleCtrlHandler));
            }

            handlerInstalled = true;

            if (!GenerateConsoleCtrlEvent(CtrlCEvent, 0))
            {
                return Failed(nameof(GenerateConsoleCtrlEvent));
            }

            // Let the target process run its Ctrl handler before we detach.
            Thread.Sleep(300);
            return true;
        }
        finally
        {
            if (handlerInstalled)
            {
                _ = SetConsoleCtrlHandler(ignore, false);
            }

            if (attached)
            {
                _ = FreeConsole();
            }

            GC.KeepAlive(ignore);
        }
    }
}

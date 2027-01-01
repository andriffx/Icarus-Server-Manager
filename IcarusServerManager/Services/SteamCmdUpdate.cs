using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace IcarusServerManager.Services;

/// <summary>Tracks one attempt. SteamCMD can report job errors on stdout even on a clean exit.</summary>
internal sealed class SteamCmdUpdate
{
    public const int MaxAttempts = 3;
    private readonly object _gate = new();
    private bool _confirmed;
    private bool _permanent;
    private string? _error;

    public static ProcessStartInfo StartInfo(string managerDirectory, string installDirectory)
    {
        var directory = Path.Combine(managerDirectory, "steamcmd");
        return new ProcessStartInfo(Path.Combine(directory, "steamcmd.exe"))
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList =
            {
                "+force_install_dir", Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDirectory)),
                "+login", "anonymous", "+app_update", "2089300", "validate", "+quit"
            }
        };
    }

    public void Observe(string line)
    {
        bool Has(string text) => line.Contains(text, StringComparison.OrdinalIgnoreCase);
        lock (_gate)
        {
            if (Has("Success! App '2089300'"))
                _confirmed = true;

            if (Has("force_install_dir before logon") || Has("disk write failure") ||
                Has("not enough disk space") || Has("access denied") || Has("no subscription") ||
                Has("invalid install path") || Has("missing file privileges"))
            {
                _permanent = true;
                _error = line.Trim();
            }
            else if (Has("Error!") || Has("failed to install app") || Has("connection failed") ||
                     Has("login failure") || Has("failed to connect"))
            {
                _error ??= line.Trim();
            }
        }
    }

    // Called after WaitForExitAsync has drained both redirected streams.
    public string? Failure(int code, string expectedExe)
    {
        if (_error != null || code != 0 || !_confirmed)
            return $"SteamCMD exited with code {code}. " + (_error ?? "Update of app 2089300 was not confirmed.");
        return File.Exists(expectedExe) ? null : $"SteamCMD reported success but the server executable is missing at {expectedExe}.";
    }

    public bool CanRetry(int attempt) => !_permanent && attempt < MaxAttempts;

    public static string? Backup(string directory, string backupDirectory)
    {
        // Directory.Exists alone hides access errors. Only an absent save directory is optional.
        try
        {
            if (!File.GetAttributes(directory).HasFlag(FileAttributes.Directory))
                throw new IOException($"Expected a Prospects folder at {directory}.");
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
        {
            return null;
        }

        var files = ProspectWorldService.GetFilesForWorldBackup(directory);
        if (files.Count == 0) return null;
        Directory.CreateDirectory(backupDirectory);
        var destination = Path.Combine(backupDirectory, $"Prospects-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip");
        var temp = destination + ".tmp";
        try
        {
            ProspectWorldService.ZipFiles(files, temp);
            using (var zip = ZipFile.OpenRead(temp))
            {
                foreach (var file in files)
                {
                    var name = Path.GetFileName(file);
                    var entry = zip.GetEntry(name) ?? throw new IOException($"Backup is missing {name}.");
                    using var original = File.OpenRead(file);
                    using var archived = entry.Open();
                    if (entry.Length != original.Length || !SHA256.HashData(archived).SequenceEqual(SHA256.HashData(original)))
                        throw new IOException($"Backup differs from {name}.");
                }
            }
            File.Move(temp, destination);
            return destination;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}

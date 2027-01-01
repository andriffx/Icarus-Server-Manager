using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IcarusServerManager.Services;

internal sealed record WorldState(string? Path, DateTime SinceUtc, DateTime? LobbyUtc, bool Confirmed);
internal sealed record SaveStamp(DateTime ModifiedUtc, long Size, string Hash);
internal sealed record VerifiedSave(WorldState World, SaveStamp? Stamp, string? BackupPath);

/// <summary>One server launch. Only engine session events may change the tracked world.</summary>
internal sealed class SaveSession
{
    private static readonly Regex Event = new(
        @"^(?:\[[^\]]*\]\s*)*LogLocalSessionSubsystem:\s*(?:Display:\s*)?(?<op>SetActiveProspectSaveState|SetActiveProspectInfo|UpdateActiveProspectInfo|ResetActiveProspect)\s*-\s*ProspectID:\s*(?<id>[^|]+)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private readonly string _directory;
    private readonly bool _expectsWorld;
    private volatile WorldState _current;
    public WorldState Current => _current;
    private volatile string _waitingFor = "a new autosave";
    public string WaitingFor => _waitingFor;

    public SaveSession(string directory, string configuredWorld, bool expectsWorld)
    {
        _directory = directory;
        _expectsWorld = expectsWorld;
        _current = new WorldState(Resolve(configuredWorld), DateTime.UtcNow, null, false);
    }

    private string? Resolve(string id)
    {
        id = id.Trim();
        if (id is "" or "." or ".." || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            id.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return null;
        return Path.Combine(_directory, id + ".json");
    }

    // Output and error callbacks are serialized by the process owner.
    public void Observe(string line)
    {
        if (!line.Contains("LogLocalSessionSubsystem:", StringComparison.Ordinal)) return;
        var match = Event.Match(line);
        if (!match.Success) return;
        var id = match.Groups["id"].Value.Trim();
        var current = _current;
        if (match.Groups["op"].Value == "ResetActiveProspect")
        {
            // Icarus also emits two NULL resets immediately before loading a prospect.
            if (current.LobbyUtc == null && (current.Confirmed && current.Path != null ||
                !current.Confirmed && !_expectsWorld && current.Path == null))
                _current = current with { LobbyUtc = DateTime.UtcNow, Confirmed = true };
            return;
        }

        var path = Resolve(id);
        if (!current.Confirmed || current.LobbyUtc != null ||
            !string.Equals(current.Path, path, StringComparison.OrdinalIgnoreCase))
            _current = new WorldState(path, DateTime.UtcNow, null, true);
    }

    public async Task<VerifiedSave> VerifyAsync(string backupDirectory, CancellationToken token)
    {
        var requested = DateTime.UtcNow;
        var initial = Current;
        _waitingFor = "a new autosave";
        // Run all large file reads and hashing off the WinForms thread.
        return await Task.Run(async () =>
        {
            var baseline = Read(initial.Path, validate: false);
            SaveStamp? candidate = null;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var world = Current;
                if (initial.Confirmed && (initial.SinceUtc != world.SinceUtc || initial.Path != world.Path))
                    throw new InvalidOperationException("World changed while waiting. Retry for the active world.");

                if (world.Path == null)
                {
                    // Only a server launched into an explicit lobby can skip the backup.
                    if (world.Confirmed && world.LobbyUtc is { } lobby && DateTime.UtcNow - lobby >= TimeSpan.FromSeconds(2))
                        return new VerifiedSave(world, null, null);
                    _waitingFor = "the active world or lobby";
                }
                else
                {
                    var modified = File.GetLastWriteTimeUtc(world.Path);
                    // NTFS last-write timestamps can lag UtcNow by one Windows clock tick.
                    var fromLobby = world.LobbyUtc is { } reset && modified >= world.SinceUtc.AddMilliseconds(-20) &&
                        modified >= reset.AddSeconds(-5) && modified <= reset.AddSeconds(5);
                    var isNew = modified >= requested && modified <= DateTime.UtcNow &&
                        (baseline == null || modified > baseline.ModifiedUtc);
                    if (fromLobby || isNew)
                    {
                        var stamp = Read(world.Path, validate: true);
                        if (stamp != null && stamp.ModifiedUtc == modified && (fromLobby || stamp.Hash != baseline?.Hash))
                        {
                            if (stamp == candidate)
                            {
                                token.ThrowIfCancellationRequested();
                                _waitingFor = "backup verification";
                                var backup = Backup(world.Path, stamp, backupDirectory, token);
                                var result = new VerifiedSave(world, stamp, backup);
                                if (StillCurrent(result)) return result;
                                throw new IOException("The world changed during backup. Retry the operation.");
                            }
                            candidate = stamp;
                            _waitingFor = "a stable save";
                        }
                        else
                        {
                            candidate = null;
                            _waitingFor = stamp == null ? "a readable, valid world JSON" : "changed save contents";
                        }
                    }
                    else
                    {
                        candidate = null;
                        _waitingFor = File.Exists(world.Path) ? "a new autosave or /ReturnToLobby" : "the world JSON file";
                    }
                }
                await Task.Delay(500, token).ConfigureAwait(false);
            }
        }, token).ConfigureAwait(false);
    }

    public bool StillCurrent(VerifiedSave save)
    {
        if (!ReferenceEquals(Current, save.World)) return false;
        if (save.World.Path == null) return save.World.LobbyUtc != null;
        var file = new FileInfo(save.World.Path);
        return file.Exists && file.LastWriteTimeUtc == save.Stamp!.ModifiedUtc && file.Length == save.Stamp.Size;
    }

    private static SaveStamp? Read(string? path, bool validate)
    {
        if (path == null) return null;
        try
        {
            // Never deny the game write/rename access, including during baseline collection.
            var modified = File.GetLastWriteTimeUtc(path);
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > int.MaxValue) return null;
            var contents = new byte[(int)stream.Length];
            stream.ReadExactly(contents);
            if (stream.Length != contents.Length || modified != File.GetLastWriteTimeUtc(path)) return null;
            if (validate)
            {
                var offset = contents.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble) ? 3 : 0;
                using var json = JsonDocument.Parse(contents.AsMemory(offset));
                var root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("ProspectInfo", out var info) || info.ValueKind != JsonValueKind.Object ||
                    !info.TryGetProperty("ProspectID", out var id) || id.ValueKind != JsonValueKind.String ||
                    !string.Equals(id.GetString(), Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase) ||
                    !root.TryGetProperty("ProspectBlob", out var blob) || blob.ValueKind != JsonValueKind.Object ||
                    !blob.TryGetProperty("BinaryBlob", out var data) || data.ValueKind != JsonValueKind.String ||
                    !data.TryGetBytesFromBase64(out var bytes) || bytes.Length == 0 ||
                    (blob.TryGetProperty("DataLength", out var length) &&
                        (length.ValueKind != JsonValueKind.Number || !length.TryGetInt64(out var size) || size != bytes.Length)))
                    return null;
            }
            return new SaveStamp(modified, contents.Length, Convert.ToHexString(SHA256.HashData(contents)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A save can be locked, missing during a rename, or only partly written. Retry until timeout.
            return null;
        }
    }

    private static string Backup(string source, SaveStamp stamp, string directory, CancellationToken token)
    {
        var folder = Path.Combine(directory, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var destination = Path.Combine(folder, Path.GetFileName(source));
        var temp = destination + ".tmp";
        try
        {
            using var input = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(true);
                output.Position = 0;
                if (output.Length != stamp.Size || Convert.ToHexString(SHA256.HashData(output)) != stamp.Hash)
                    throw new IOException("Backup does not match the verified save.");
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination);
            return destination;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}

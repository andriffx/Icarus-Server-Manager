using System.Text.RegularExpressions;
using IcarusServerManager.Models;

namespace IcarusServerManager.Services;

/// <summary>Tracks connections from stdout and stderr independently of prospect saves and console filters.</summary>
internal sealed class ServerOutputPlayerTracker
{
    private static readonly Regex SingleQuoted = new("'([^']{1,64})'", RegexOptions.Compiled);
    private static readonly Regex Connection = new(
        @"\b(AddConnectedPlayer|FinaliseConnectedPlayerInitialisation|RemoveConnectedPlayer)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AccountId = new(
        @"\b(?:SteamID(?:64)?|UserID)\s*[:=]\s*(?:Steam:)?\s*(\d{1,20})\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ManagerLogPrefix = new(
        @"^(?:\[[^\]]+\]\s*){1,2}", RegexOptions.Compiled);

    private readonly object _gate = new();
    private readonly List<PlayerSession> _online = new();
    private readonly List<PlayerActivity> _history = new();

    public event Action? Changed;
    public IReadOnlyList<PlayerSession> Online { get { lock (_gate) return _online.ToArray(); } }
    public IReadOnlyList<PlayerActivity> History { get { lock (_gate) return _history.ToArray(); } }
    public IReadOnlyCollection<string> HintNames => Online.Select(p => p.Name).ToArray();
    public int OnlineCount { get { lock (_gate) return _online.Count; } }

    public void Clear()
    {
        lock (_gate)
        {
            if (_online.Count == 0) return;
            var now = DateTimeOffset.UtcNow;
            foreach (var player in _online)
            {
                Record(player, PlayerActivityKind.ServerStopped, now);
            }
            _online.Clear();
        }
        Changed?.Invoke();
    }

    private void Record(PlayerSession player, PlayerActivityKind kind, DateTimeOffset now)
    {
        _history.Insert(0, new PlayerActivity(player, kind, now));
        if (_history.Count > 500) _history.RemoveAt(_history.Count - 1);
    }

    public PlayerLogLineResult ProcessLogLine(string line, DateTimeOffset? observedAt = null)
    {
        if (string.IsNullOrWhiteSpace(line)) return PlayerLogLineResult.None;
        var core = StripOptionalManagerPrefixes(line);
        if (core.Contains("LogChat:", StringComparison.OrdinalIgnoreCase) ||
            core.Contains("GlobalChat:", StringComparison.OrdinalIgnoreCase) ||
            core.Contains("LocalChat:", StringComparison.OrdinalIgnoreCase))
        {
            return PlayerLogLineResult.None;
        }

        var connection = Connection.Match(core);
        bool leaving;
        string? name;
        if (connection.Success)
        {
            leaving = connection.Value.Equals("RemoveConnectedPlayer", StringComparison.OrdinalIgnoreCase);
            name = TryExtractPlayerNameColon(core);
        }
        else
        {
            var lower = core.ToLowerInvariant();
            if (lower.Contains("logconnectedplayers") && lower.Contains("servertrycompleteplayerinitialisation"))
                return PlayerLogLineResult.None;
            leaving = LooksLikeGenericLeave(lower);
            if (!leaving && !LooksLikeGenericJoin(lower)) return PlayerLogLineResult.None;
            name = TryExtractName(core);
        }

        var idMatch = AccountId.Match(core);
        var id = idMatch.Success ? idMatch.Groups[1].Value : null;
        if (string.IsNullOrWhiteSpace(name) && (!leaving || id == null)) return PlayerLogLineResult.None;

        PlayerLogLineResult result;
        lock (_gate)
        {
            var now = observedAt ?? DateTimeOffset.UtcNow;
            var player = id == null ? null : _online.Find(p => p.UserId == id);
            if (player == null && name != null)
            {
                // A name-only event is ambiguous when two connected accounts share a display name.
                var matches = _online.Where(p => (id == null || p.UserId == null) &&
                    p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length > 1) return PlayerLogLineResult.None;
                player = matches.SingleOrDefault();
            }

            // The first log line with an ID can arrive after the initial name-only join.
            if (player is { UserId: null } && id != null)
            {
                var identified = player with { UserId = id };
                _online[_online.IndexOf(player)] = identified;
                var index = _history.FindIndex(e => ReferenceEquals(e.Player, player));
                if (index >= 0) _history[index] = _history[index] with { Player = identified };
                player = identified;
            }
            else if (player != null && !leaving)
            {
                return PlayerLogLineResult.None;
            }

            if (leaving)
            {
                if (player == null) return PlayerLogLineResult.None;
                _online.Remove(player);
                Record(player, PlayerActivityKind.Left, now);
                result = new PlayerLogLineResult(PlayerLogHintKind.Left, player.Name);
            }
            else if (player != null)
            {
                result = PlayerLogLineResult.None;
            }
            else
            {
                var joined = new PlayerSession(name!, id, now);
                _online.Add(joined);
                Record(joined, PlayerActivityKind.Joined, now);
                result = new PlayerLogLineResult(PlayerLogHintKind.Joined, joined.Name);
            }
        }

        Changed?.Invoke();
        return result;
    }

    private static string StripOptionalManagerPrefixes(string line)
    {
        var s = line.Trim();
        for (var i = 0; i < 4; i++)
        {
            var m = ManagerLogPrefix.Match(s);
            if (!m.Success)
            {
                break;
            }

            s = s[m.Length..].TrimStart();
        }

        return s;
    }

    private static string NormalizePlayerName(string raw)
    {
        var s = raw.Trim();
        if (s.Length is < 1 or > 64)
        {
            return string.Empty;
        }

        return s;
    }

    private static bool LooksLikeGenericLeave(string lower) =>
        ContainsWord(lower, "disconnected")
        || ContainsWord(lower, "disconnect")
        || ContainsWord(lower, "logout")
        || (ContainsWord(lower, "left") && (lower.Contains("player", StringComparison.Ordinal) || lower.Contains("session", StringComparison.Ordinal) || lower.Contains("game", StringComparison.Ordinal)));

    private static bool LooksLikeGenericJoin(string lower) =>
        ContainsWord(lower, "joined")
        || ContainsWord(lower, "joining")
        || (ContainsWord(lower, "connected") && (lower.Contains("player", StringComparison.Ordinal) || lower.Contains("login", StringComparison.Ordinal) || lower.Contains("client", StringComparison.Ordinal)))
        || (ContainsWord(lower, "login") && lower.Contains("success", StringComparison.Ordinal));

    private static bool ContainsWord(string haystack, string word)
    {
        var i = 0;
        while (i < haystack.Length)
        {
            i = haystack.IndexOf(word, i, StringComparison.Ordinal);
            if (i < 0)
            {
                return false;
            }

            var end = i + word.Length;
            var beforeOk = i == 0 || !char.IsLetterOrDigit(haystack[i - 1]);
            var afterOk = end >= haystack.Length || !char.IsLetterOrDigit(haystack[end]);
            if (beforeOk && afterOk)
            {
                return true;
            }

            i++;
        }

        return false;
    }

    private static string? TryExtractName(string line)
    {
        var pipeName = TryExtractPlayerNameColon(line);
        if (!string.IsNullOrEmpty(pipeName))
        {
            return pipeName;
        }

        var m = SingleQuoted.Match(line);
        if (m.Success)
        {
            return m.Groups[1].Value.Trim();
        }

        var q1 = line.LastIndexOf('"');
        if (q1 > 0)
        {
            var q0 = line.LastIndexOf('"', q1 - 1);
            if (q0 >= 0 && q1 - q0 > 1)
            {
                var inner = line.Substring(q0 + 1, q1 - q0 - 1).Trim();
                if (inner.Length is >= 1 and <= 64 && !inner.Contains('\\', StringComparison.Ordinal) && !inner.Contains(':', StringComparison.Ordinal))
                {
                    return inner;
                }
            }
        }

        return null;
    }

    /// <summary>Player: Name or PlayerName: Name (Icarus-style tail fields).</summary>
    private static string? TryExtractPlayerNameColon(string line)
    {
        var lower = line.ToLowerInvariant();
        var idx = lower.LastIndexOf("playername:", StringComparison.Ordinal);
        if (idx < 0)
        {
            idx = lower.LastIndexOf("player:", StringComparison.Ordinal);
        }

        if (idx < 0)
        {
            return null;
        }

        var start = line.IndexOf(':', idx) + 1;
        if (start <= 0 || start >= line.Length)
        {
            return null;
        }

        var tail = line[start..].Trim();
        var pipe = tail.IndexOf('|');
        if (pipe >= 0)
        {
            tail = tail[..pipe].Trim();
        }

        tail = NormalizePlayerName(tail);
        return tail.Length is >= 1 and <= 64 ? tail : null;
    }
}

namespace IcarusServerManager.Models;

internal sealed record PlayerSession(string Name, string? UserId, DateTimeOffset JoinedAt)
{
    public string? SteamId => UserId is { Length: 17 } && UserId.StartsWith("76561", StringComparison.Ordinal)
        && UserId.All(char.IsAsciiDigit) ? UserId : null;

    public TimeSpan DurationAt(DateTimeOffset at) => at > JoinedAt ? at - JoinedAt : TimeSpan.Zero;
}

internal enum PlayerActivityKind { Joined, Left, ServerStopped }

internal sealed record PlayerActivity(PlayerSession Player, PlayerActivityKind Kind, DateTimeOffset Time)
{
    public TimeSpan? Duration => Kind == PlayerActivityKind.Joined ? null : Player.DurationAt(Time);
}

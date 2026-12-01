namespace Shared.Contracts.Events;

public sealed record ChannelMemberJoined(Guid ChannelId, Guid UserId, string Role);
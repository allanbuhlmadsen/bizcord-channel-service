namespace ChannelService.Service;

public class InvalidChannelNameException : Exception
{
    public InvalidChannelNameException(string message)
        : base(message)
    {
    }
}

public class ChannelNameAlreadyExistsException : Exception
{
    public ChannelNameAlreadyExistsException(string name)
        : base($"A channel named '{name}' already exists.")
    {
    }
}

public class AlreadyAMemberException : Exception
{
    public AlreadyAMemberException(Guid userId, Guid channelId)
        : base($"User '{userId}' is already a member of channel '{channelId}'.")
    {
    }
}
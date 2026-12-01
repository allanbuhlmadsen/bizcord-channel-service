using Shared.Contracts.Events;
using ChannelService.Contracts;
using ChannelService.Data;
using ChannelService.Models;
using ChannelService.Shared;
using ChannelService.Messaging;

namespace ChannelService.Service;

public sealed class ChannelAppService : IChannelAppService
{
    private readonly IChannelRepository _repository;
    private readonly IConverter<Channel, ChannelDto> _converter;
    private readonly IMessageClient _messageClient;
    private readonly ILogger<ChannelAppService> _logger;

    public ChannelAppService(
        IChannelRepository repository,
        IConverter<Channel, ChannelDto> converter,
        IMessageClient messageClient,
        ILogger<ChannelAppService> logger)
    {
        _repository = repository;
        _converter = converter;
        _messageClient = messageClient;
        _logger = logger;
    }

    public async Task<IEnumerable<ChannelDto>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        var channels = await _repository.GetAllAsync(cancellationToken);
        return channels.Select(_converter.Convert);
    }

    public async Task<ChannelDto?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var channel = await _repository.GetByIdAsync(id, cancellationToken);
        return channel is null ? null : _converter.Convert(channel);
    }

    
    public async Task<IEnumerable<ChannelDto>> GetForUserAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var channels = await _repository.GetAllAsync(cancellationToken);

        return channels
            .Where(channel => channel.Members.Any(member => member.UserId == userId))
            .Select(_converter.Convert);
    }

    public async Task<ChannelMembershipDto?> GetMembershipAsync(
        Guid channelId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var channel = await _repository.GetByIdAsync(channelId, cancellationToken);

        if (channel is null)
        {
            return null;
        }

        var member = channel.Members.FirstOrDefault(m => m.UserId == userId);

        return new ChannelMembershipDto
        {
            ChannelId = channel.Id,
            UserId = userId,
            IsMember = member is not null,
            Role = member?.Role.ToString()
        };
    }

    public async Task<IEnumerable<ChannelMemberDto>?> GetMembersAsync(
        Guid channelId,
        CancellationToken cancellationToken = default)
    {
        var channel = await _repository.GetByIdAsync(channelId, cancellationToken);

        if (channel is null)
        {
            return null;
        }

        return channel.Members
            .Select(member => new ChannelMemberDto
            {
                UserId = member.UserId,
                Role = member.Role.ToString(),
                JoinedAt = member.JoinedAt
            })
            .ToList();
    }

    public async Task<ChannelDto> CreateAsync(
        CreateChannelRequest request,
        Guid? createdBy,
        CancellationToken cancellationToken = default)
    {
        var name = ParseName(request.Name);

        if (await _repository.NameExistsAsync(name.Value, cancellationToken))
        {
            throw new ChannelNameAlreadyExistsException(name.Value);
        }

        var channel = Channel.Create(name, request.Description ?? string.Empty);

        if (createdBy is not null)
        {
            channel.AddMember(createdBy.Value, MemberRole.Admin);
        }

        await _repository.AddAsync(channel, cancellationToken);

        try
        {
            await _messageClient.PublishAsync(
                new ChannelCreated(channel.Id, channel.Name.Value),
                cancellationToken);
        }
        catch (Exception exception)
        {
            // Degrade rather than fail: the channel exists and the caller gets
            // it back. What is lost is the announcement — other services will
            // not learn about this channel. See failure-points.md.
            _logger.LogError(
                exception,
                "Channel {ChannelId} was created but ChannelCreated could not be published",
                channel.Id);
        }

        return _converter.Convert(channel);
    }

    public async Task<ChannelDto?> UpdateAsync(
        Guid id,
        UpdateChannelRequest request,
        CancellationToken cancellationToken = default)
    {
        var channel = await _repository.GetByIdAsync(id, cancellationToken);
        if (channel is null)
        {
            return null;
        }

        var name = ParseName(request.Name);

        if (name.Value != channel.Name.Value
            && await _repository.NameExistsAsync(name.Value, cancellationToken))
        {
            throw new ChannelNameAlreadyExistsException(name.Value);
        }

        channel.Rename(name);
        channel.ChangeDescription(request.Description ?? string.Empty);

        await _repository.UpdateAsync(channel, cancellationToken);

        return _converter.Convert(channel);
    }

    public async Task<bool> DeleteAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var channel = await _repository.GetByIdAsync(id, cancellationToken);
        if (channel is null)
        {
            return false;
        }

        await _repository.DeleteAsync(channel, cancellationToken);
        return true;
    }

    public async Task<ChannelMemberDto?> JoinAsync(
    Guid channelId,
    Guid userId,
    CancellationToken cancellationToken = default)
    {
        var channel = await _repository.GetByIdAsync(channelId, cancellationToken);

        if (channel is null)
        {
            return null;
        }

        if (channel.Members.Any(member => member.UserId == userId))
        {
            throw new AlreadyAMemberException(userId, channelId);
        }

        var joined = channel.AddMember(userId, MemberRole.Member);

        await _repository.AddMemberAsync(channel, joined, cancellationToken);

        try
        {
            await _messageClient.PublishAsync(
                new ChannelMemberJoined(channel.Id, userId, joined.Role.ToString()),
                cancellationToken);
        }
        catch (Exception exception)
        {
            // Same choice as CreateAsync: the membership exists and the caller
            // gets it back. What is lost is the announcement. See failure-points.md.
            _logger.LogError(
                exception,
                "User {UserId} joined channel {ChannelId} but ChannelMemberJoined could not be published",
                userId,
                channel.Id);
        }

        return new ChannelMemberDto
        {
            UserId = joined.UserId,
            Role = joined.Role.ToString(),
            JoinedAt = joined.JoinedAt
        };
    }

    private static ChannelName ParseName(string? value)
    {
        try
        {
            return ChannelName.Create(value ?? string.Empty);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidChannelNameException(StripParameterName(exception));
        }
    }

    private static string StripParameterName(ArgumentException exception)
    {
        if (exception.ParamName is null)
        {
            return exception.Message;
        }

        return exception.Message
            .Replace($" (Parameter '{exception.ParamName}')", string.Empty);
    }
}
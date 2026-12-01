using ChannelService.Models;
using Microsoft.EntityFrameworkCore;

namespace ChannelService.Data;

public sealed class ChannelRepository : IChannelRepository
{
    private readonly ChannelContext _context;

    public ChannelRepository(ChannelContext context)
    {
        _context = context;
    }

    public async Task<IEnumerable<Channel>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        return await _context.Channels
            .Include(c => c.Members)
            .ToListAsync(cancellationToken);
    }

    public async Task<Channel?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        return await _context.Channels
            .Include(c => c.Members)
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
    }

    public async Task<Channel> AddAsync(
        Channel channel,
        CancellationToken cancellationToken = default)
    {
        await _context.Channels.AddAsync(channel, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        return channel;
    }

    public async Task UpdateAsync(
        Channel channel,
        CancellationToken cancellationToken = default)
    {
        // The channel must have been loaded through this same repository, and is
        // therefore tracked by this context. The change tracker already knows which
        // of its properties changed. Calling Update() here would overrule it and
        // mark every member Modified, including any that is in fact new.
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task AddMemberAsync(
        Channel channel,
        ChannelMember member,
        CancellationToken cancellationToken = default)
    {
        // The channel is tracked; the member is not. Entity Framework Core decides
        // whether an unknown object is new by looking at its key, and ChannelMember
        // assigns its own Id in Create. The key is therefore already set when the
        // change tracker first sees the member, and it concludes that the row exists
        // and must be updated. Saying Added answers that question rather than
        // leaving it to be inferred from the key.
        _context.Entry(member).State = EntityState.Added;
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(
        Channel channel,
        CancellationToken cancellationToken = default)
    {
        _context.Channels.Remove(channel);
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> NameExistsAsync(
        string name,
        CancellationToken cancellationToken = default)
    {
        return await _context.Channels
            .AnyAsync(c => c.Name.Value == name, cancellationToken);
    }
}
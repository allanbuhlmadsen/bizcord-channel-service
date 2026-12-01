using ChannelService.Data;
using ChannelService.Models;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace ChannelService.Tests.Data;

public class ChannelRepositoryTests
{
    // Every context opened with the same name reaches the same in-memory store,
    // but brings its own empty change tracker. Reading through a fresh one is
    // therefore the only way to see what was actually saved rather than what
    // happens to still be in memory from the write.
    private static ChannelContext OpenContext(string databaseName)
    {
        var options = new DbContextOptionsBuilder<ChannelContext>()
            .UseInMemoryDatabase(databaseName)
            .Options;

        return new ChannelContext(options);
    }

    [Fact]
    public async Task AddMemberAsync_StoresTheMember_OnAChannelAlreadyInTheDatabase()
    {
        // Arrange
        var databaseName = Guid.NewGuid().ToString();
        var userId = Guid.NewGuid();

        var channel = Channel.Create(
            ChannelName.Create("general"), "General discussion");
        channel.AddMember(Guid.NewGuid(), MemberRole.Admin);

        await using (var seeding = OpenContext(databaseName))
        {
            await new ChannelRepository(seeding).AddAsync(channel);
        }

        // Act
        await using (var writing = OpenContext(databaseName))
        {
            var repository = new ChannelRepository(writing);
            var stored = await repository.GetByIdAsync(channel.Id);
            var member = stored!.AddMember(userId, MemberRole.Member);

            await repository.AddMemberAsync(stored, member);
        }

        // Assert
        await using var reading = OpenContext(databaseName);
        var reloaded = await new ChannelRepository(reading).GetByIdAsync(channel.Id);
        var saved = reloaded!.Members.SingleOrDefault(m => m.UserId == userId);

        saved.Should().NotBeNull();
        saved!.Role.Should().Be(MemberRole.Member);
    }

    [Fact]
    public async Task UpdateAsync_StoresAChangedName()
    {
        // Arrange
        var databaseName = Guid.NewGuid().ToString();

        var channel = Channel.Create(
            ChannelName.Create("general"), "General discussion");

        await using (var seeding = OpenContext(databaseName))
        {
            await new ChannelRepository(seeding).AddAsync(channel);
        }

        // Act
        await using (var writing = OpenContext(databaseName))
        {
            var repository = new ChannelRepository(writing);
            var stored = await repository.GetByIdAsync(channel.Id);
            stored!.Rename(ChannelName.Create("announcements"));

            await repository.UpdateAsync(stored);
        }

        // Assert
        await using var reading = OpenContext(databaseName);
        var reloaded = await new ChannelRepository(reading).GetByIdAsync(channel.Id);

        reloaded!.Name.Value.Should().Be("announcements");
    }

    [Fact]
    public async Task UpdateAsync_StoresThatAMemberWasRemoved()
    {
        // Arrange
        var databaseName = Guid.NewGuid().ToString();
        var userId = Guid.NewGuid();

        var channel = Channel.Create(
            ChannelName.Create("general"), "General discussion");
        channel.AddMember(userId, MemberRole.Admin);

        await using (var seeding = OpenContext(databaseName))
        {
            await new ChannelRepository(seeding).AddAsync(channel);
        }

        // Act
        await using (var writing = OpenContext(databaseName))
        {
            var repository = new ChannelRepository(writing);
            var stored = await repository.GetByIdAsync(channel.Id);
            stored!.RemoveMember(userId);

            await repository.UpdateAsync(stored);
        }

        // Assert
        await using var reading = OpenContext(databaseName);
        var reloaded = await new ChannelRepository(reading).GetByIdAsync(channel.Id);

        reloaded!.Members.Should().BeEmpty();
    }
}
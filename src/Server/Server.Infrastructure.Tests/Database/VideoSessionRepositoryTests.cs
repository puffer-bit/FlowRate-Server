using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Server.Core.Models.HybridSession;
using Server.Database;
using Server.Infrastructure.Database.Repositories;
using Shared.Enums.WebRTC;
using Xunit;

namespace Server.Infrastructure.Tests.Database;

[Trait("Category", "DatabaseProvider")]
public sealed class VideoSessionRepositoryTests : IDisposable
{
    private readonly RepositoryTestDatabase _database = new();
    private readonly TestContextFactory _factory;
    private readonly VideoSessionRepository _repository;

    public VideoSessionRepositoryTests()
    {
        _factory = new TestContextFactory(_database.Options);
        _repository = new VideoSessionRepository(_factory);

        using var context = _factory.CreateDbContext();
        context.Database.Migrate();
    }

    public void Dispose()
    {
        _database.Dispose();
    }

    private sealed class TestContextFactory(DbContextOptions<ServerDbContext> options) : IDbContextFactory<ServerDbContext>
    {
        public ServerDbContext CreateDbContext() => new(options);
    }

    [Fact]
    public async Task Update_SavesTheSettingsAndKeepsTheCreationTime()
    {
        var model = HybridSessionModel.Create("coordinator", "room", 10, WebRTCEngine.Mediasoup);
        model.Id = await _repository.AddAsync(model);
        var createdAt = await CreatedAt(model.Id);

        model.Rename("lounge");
        model.ChangeCapacity(5);
        model.SetApprovalRequired(true);
        await _repository.UpdateAsync(model);

        var saved = await _repository.GetByIdAsync(model.Id);
        Assert.NotNull(saved);
        Assert.Equal(("lounge", 5, true), (saved.Name, saved.Capacity, saved.IsApprovalRequired));
        Assert.Equal(createdAt, await CreatedAt(model.Id));
    }

    /// <summary>The migration that takes the media settings out of the sessions, both ways, over a saved session.</summary>
    [Fact]
    public async Task RemovingTheMediaSettings_KeepsTheSession_AndCanBeUndone()
    {
        var model = HybridSessionModel.Create("coordinator", "room", 7, WebRTCEngine.Mediasoup, true);
        model.Id = await _repository.AddAsync(model);

        await using (var context = _factory.CreateDbContext())
        {
            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync("WebClient");
            Assert.Equal(1000, (await context.Database
                .SqlQueryRaw<int>("SELECT \"KeyFrameRequestDelayMs\" AS \"Value\" FROM \"HybridSessions\"").ToListAsync()).Single());
            await migrator.MigrateAsync();
        }

        var saved = await _repository.GetByIdAsync(model.Id);
        Assert.Equal(("room", 7, true), (saved!.Name, saved.Capacity, saved.IsApprovalRequired));
    }

    private async Task<DateTimeOffset> CreatedAt(int sessionId)
    {
        await using var context = _factory.CreateDbContext();
        return (await context.VideoSessionsEntities.SingleAsync(s => s.Id == sessionId)).CreatedAt;
    }
}

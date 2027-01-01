using Microsoft.EntityFrameworkCore;
using Server.Core.Models.User;
using Server.Infrastructure.Database.Repositories;
using Xunit;

namespace Server.Infrastructure.Tests.Database;

[Trait("Category", "DatabaseProvider")]
public sealed class UserRelationRepositoryTests : IDisposable
{
    private const string Coordinator = "coordinator";

    private readonly RepositoryTestDatabase _database = new();
    private readonly UserRelationRepository _repository;
    private readonly UserRepository _users;

    public UserRelationRepositoryTests()
    {
        using var context = _database.CreateDbContext();
        context.Database.Migrate();
        _repository = new UserRelationRepository(_database);
        _users = new UserRepository(_database);
    }

    public void Dispose() => _database.Dispose();

    private async Task<int> Add(string name, string coordinator = Coordinator) =>
        await _users.AddAsync(UserModel.Create(coordinator, name, null, DateTimeOffset.UtcNow), null);

    [Fact]
    public async Task Save_ReplacesTheRelation_AndRemovesAnEmptyOne()
    {
        var (alice, bob) = (await Add("alice"), await Add("bob"));
        await _repository.SaveAsync(new UserRelation(alice, bob, true, false));
        await _repository.SaveAsync(new UserRelation(alice, bob, true, true));
        await _repository.SaveAsync(new UserRelation(bob, alice, true, false));
        Assert.Equal(new UserRelation(alice, bob, true, true),
            Assert.Single(await _repository.GetByCoordinatorIdAsync(Coordinator), r => r.OwnerUserId == alice));

        await _repository.SaveAsync(new UserRelation(alice, bob, false, false));
        await _repository.SaveAsync(new UserRelation(alice, bob, false, false));
        Assert.Equal(bob, Assert.Single(await _repository.GetByCoordinatorIdAsync(Coordinator)).OwnerUserId);
    }

    [Fact]
    public async Task Relations_AreThoseOfTheirCoordinator()
    {
        var (alice, bob) = (await Add("alice", "other"), await Add("bob", "other"));
        await _repository.SaveAsync(new UserRelation(alice, bob, true, false));
        Assert.Empty(await _repository.GetByCoordinatorIdAsync(Coordinator));
        Assert.Single(await _repository.GetByCoordinatorIdAsync("other"));
    }

    [Fact]
    public async Task Relations_GoAwayWithEitherUser()
    {
        var (alice, bob, carol) = (await Add("alice"), await Add("bob"), await Add("carol"));
        await _repository.SaveAsync(new UserRelation(alice, bob, true, false));
        await _repository.SaveAsync(new UserRelation(bob, carol, false, true));
        await _repository.SaveAsync(new UserRelation(carol, alice, true, false));

        await _users.RemoveAsync(bob);

        Assert.Equal(carol, Assert.Single(await _repository.GetByCoordinatorIdAsync(Coordinator)).OwnerUserId);
    }
}

using Microsoft.EntityFrameworkCore;
using Server.Application.Coordinator.Authentication;
using Server.Core.Models.User;
using Server.Infrastructure.Database.Repositories;
using Xunit;

namespace Server.Infrastructure.Tests.Database;

/// <summary>The users of one coordinator are not seen from another, and their names are unique within it only.</summary>
[Trait("Category", "DatabaseProvider")]
public sealed class UserCoordinatorIsolationTests : IDisposable
{
    private const string First = "first";
    private const string Second = "second";
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private readonly RepositoryTestDatabase _database = new();
    private readonly UserRepository _users;

    public UserCoordinatorIsolationTests()
    {
        using var context = _database.CreateDbContext();
        context.Database.Migrate();
        _users = new UserRepository(_database);
    }

    public void Dispose() => _database.Dispose();

    private Task<int> Add(string coordinator, string name) =>
        _users.AddAsync(UserModel.Create(coordinator, name, null, Now),
            new UserRecoveryKeys(SecretHash.Of(coordinator + name), [1, 2]));

    [Fact]
    public async Task GetAll_ReturnsOnlyTheUsersOfTheCoordinator()
    {
        var alice = await Add(First, "alice");
        var bob = await Add(First, "bob");
        await Add(Second, "carol");

        var users = await _users.GetAllAsync(First);

        Assert.Equal([alice, bob], users.Keys.Order());
        Assert.All(users.Values, user => Assert.Equal(First, user.CoordinatorInstanceId));
    }

    [Fact]
    public async Task Username_OfAnotherCoordinator_IsNotTaken()
    {
        await Add(Second, "alice");

        Assert.False(await _users.IsUsernameTakenAsync(First, "alice", 0));
        Assert.False(await _users.IsUsernameTakenAsync(First, "ALICE", 0));
        Assert.True(await _users.IsUsernameTakenAsync(Second, "ALICE", 0));
    }

    [Fact]
    public async Task Username_TakenByTheUserItself_IsNotTaken()
    {
        var alice = await Add(First, "alice");
        await Add(Second, "alice");

        Assert.False(await _users.IsUsernameTakenAsync(First, "alice", alice));
    }

    [Fact]
    public async Task SameName_CanBeSavedOnTwoCoordinators_AndIsFoundOnEach()
    {
        var first = await Add(First, "alice");
        var second = await Add(Second, "alice");

        Assert.Equal(first, (await _users.GetByUsernameAsync(First, "alice"))?.Id);
        Assert.Equal(second, (await _users.GetByUsernameAsync(Second, "alice"))?.Id);
    }

    [Fact]
    public async Task UsernamesStartingWith_AreThoseOfTheCoordinator()
    {
        await Add(First, "DefaultUsername1");
        await Add(Second, "DefaultUsername2");

        var names = await _users.GetUsernamesStartingWithAsync(First, "DefaultUsername");

        Assert.Equal(["DefaultUsername1"], names);
    }
}

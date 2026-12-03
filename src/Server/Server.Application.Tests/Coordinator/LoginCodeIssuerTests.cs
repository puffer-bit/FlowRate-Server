using Microsoft.Extensions.Time.Testing;
using Moq;
using Server.Application.Abstractions.Persistence;
using Server.Application.Coordinator.Authentication;

namespace Server.Application.Tests.Coordinator;

public class LoginCodeIssuerTests
{
    private const string CoordinatorId = "coordinator";
    private const int UserId = 7;

    [Fact]
    public async Task Issue_ReplacesTheCodesOfTheUser_AndKeepsOnlyTheHash()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var codes = new Mock<IUserLoginCodeRepository>(MockBehavior.Strict);
        var sequence = new MockSequence();
        codes.InSequence(sequence).Setup(c => c.DeleteByUserAsync(CoordinatorId, UserId, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        byte[]? stored = null;
        codes.InSequence(sequence).Setup(c => c.AddAsync(CoordinatorId, UserId, It.IsAny<byte[]>(), time.GetUtcNow(),
                time.GetUtcNow() + LoginCodes.Lifetime, It.IsAny<CancellationToken>()))
            .Callback((string _, int _, byte[] hash, DateTimeOffset _, DateTimeOffset _, CancellationToken _) =>
                stored = hash)
            .Returns(Task.CompletedTask);

        var issued = await new LoginCodeIssuer(codes.Object, CoordinatorId, time).IssueAsync(UserId);

        Assert.Equal(time.GetUtcNow() + LoginCodes.Lifetime, issued.ExpiresAt);
        Assert.Equal(LoginCodes.Hash(issued.Code), stored);
    }
}

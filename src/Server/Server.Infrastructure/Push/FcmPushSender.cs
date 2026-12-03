using Server.Application.Abstractions.Push;
using Server.Push;
using Shared.Enums;

namespace Server.Infrastructure.Push;

public sealed class FcmPushSender : IPushSender, IDisposable
{
    private readonly IFcmClient _client;
    private readonly IDisposable? _connections;

    /// <param name="connections">What the client sends with, disposed with the sender.</param>
    public FcmPushSender(IFcmClient client, IDisposable? connections = null)
    {
        _client = client;
        _connections = connections;
    }

    public void Dispose() => _connections?.Dispose();

    public bool IsEnabled => true;

    public async Task<PushSendResult> SendAsync(PushMessage message, CancellationToken cancellationToken = default)
    {
        var result = await _client.SendAsync(
            new FcmMessage(message.Token, message.Platform.ToFcm(), message.KeyId, message.Payload, message.TimeToLiveSeconds),
            cancellationToken);

        return new PushSendResult(result.Status switch
        {
            FcmSendStatus.Delivered => PushSendStatus.Delivered,
            FcmSendStatus.TokenInvalid => PushSendStatus.TokenInvalid,
            _ => PushSendStatus.Failed
        }, result.Detail);
    }
}

internal static class PushPlatformMapper
{
    public static FcmPlatform ToFcm(this PushPlatform platform) =>
        platform == PushPlatform.Ios ? FcmPlatform.Ios : FcmPlatform.Android;
}

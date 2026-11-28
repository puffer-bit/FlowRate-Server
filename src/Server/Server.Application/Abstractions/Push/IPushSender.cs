using Shared.Enums;

namespace Server.Application.Abstractions.Push;

public sealed record PushMessage(string Token, PushPlatform Platform, string KeyId, string Payload, int? TimeToLiveSeconds = null);

public enum PushSendStatus
{
    Delivered,
    TokenInvalid,
    Failed
}

public readonly record struct PushSendResult(PushSendStatus Status, string? Detail = null);

public interface IPushSender
{
    bool IsEnabled { get; }

    Task<PushSendResult> SendAsync(PushMessage message, CancellationToken cancellationToken = default);
}

/// <summary>How the server sends push notifications, as its configuration says.</summary>
public enum PushTransport
{
    None,

    /// <summary>Straight to Firebase Cloud Messaging with the server's own service account.</summary>
    Fcm,

    /// <summary>Through a push relay that holds the service account.</summary>
    Relay
}

/// <summary>Makes the push sender of each coordinator, which sends through the coordinator's proxy.</summary>
public interface IPushSenderFactory
{
    PushTransport Transport { get; }

    /// <param name="proxy">Read on every request, so a changed proxy applies to the next push.</param>
    /// <returns>A sender the caller owns; it is disposable when it holds connections.</returns>
    IPushSender Create(Func<Server.Core.Models.Coordinator.Settings.CoordinatorProxySettings> proxy);
}

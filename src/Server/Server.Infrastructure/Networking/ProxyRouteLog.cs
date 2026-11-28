using Microsoft.Extensions.Logging;
using Server.Networking;

namespace Server.Infrastructure.Networking;

/// <summary>
/// Logs how the requests of one service go: each fall back to the proxy in detail, and a failing proxy as a
/// warning at most once a minute, so that a proxy that is down does not flood the log.
/// </summary>
public sealed class ProxyRouteLog(ILogger logger, string service, TimeProvider? time = null)
{
    private static readonly TimeSpan WarningInterval = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private long _lastWarningTicks = long.MinValue;

    public void FellBack(Uri uri, Exception? reason) =>
        logger.LogDebug(reason, "{Service}: {Host} cannot be reached straight ({Reason}); going through the proxy.",
            service, uri.Host, reason == null ? "451 Unavailable For Legal Reasons" : reason.GetBaseException().Message);

    public void ProxyFailed(Uri uri, Socks5Exception failure)
    {
        var now = _time.GetUtcNow().UtcTicks;
        var last = Interlocked.Read(ref _lastWarningTicks);
        if (last != long.MinValue && now - last < WarningInterval.Ticks)
        {
            logger.LogDebug(failure, "{Service}: the proxy failed for {Host}.", service, uri.Host);
            return;
        }

        if (Interlocked.CompareExchange(ref _lastWarningTicks, now, last) == last)
            logger.LogWarning("{Service}: the proxy failed for {Host}: {Reason}", service, uri.Host, failure.Message);
    }
}

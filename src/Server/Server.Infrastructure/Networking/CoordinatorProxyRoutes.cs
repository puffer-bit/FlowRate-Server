using Server.Core.Models.Coordinator.Settings;
using Server.Networking;

namespace Server.Infrastructure.Networking;

public static class CoordinatorProxyRoutes
{
    /// <summary>How the requests of one service of the coordinator go under these settings.</summary>
    public static ProxyRouteOptions ToRouteOptions(this CoordinatorProxySettings settings, ProxyService service)
    {
        var route = settings.RouteOf(service);
        if (route == ProxyRoute.Off || settings.Host == null)
            return ProxyRouteOptions.Direct;

        return new ProxyRouteOptions(
            route == ProxyRoute.Always ? ProxyMode.Always : ProxyMode.Fallback,
            new Socks5Proxy(settings.Host, settings.Port, settings.Username, settings.Password),
            // Pushes always send host names: their hosts are fixed and need no check
            service == ProxyService.LinkPreviews && settings.RemoteDns);
    }
}

using System.Net.Security;
using System.Security.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace Server.Infrastructure.Security;

public static class TlsListenOptions
{
    /// <summary>
    /// HTTPS with the owner's certificate and its chain, asked at every handshake: a certificate chosen in the panel
    /// or renewed applies to new connections at once.
    /// </summary>
    public static ListenOptions UseHttps(this ListenOptions listen, ITlsCertificateSelector certificates, string owner,
        SslProtocols protocols = SslProtocols.None)
    {
        // The callback leaves ALPN to us; offer what the endpoint speaks
        var applicationProtocols = new List<SslApplicationProtocol>();
        if (listen.Protocols.HasFlag(HttpProtocols.Http2))
            applicationProtocols.Add(SslApplicationProtocol.Http2);
        if (listen.Protocols.HasFlag(HttpProtocols.Http1))
            applicationProtocols.Add(SslApplicationProtocol.Http11);

        return listen.UseHttps(new TlsHandshakeCallbackOptions
        {
            OnConnection = _ => ValueTask.FromResult(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = certificates.GetContext(owner),
                EnabledSslProtocols = protocols,
                ApplicationProtocols = applicationProtocols
            })
        });
    }
}

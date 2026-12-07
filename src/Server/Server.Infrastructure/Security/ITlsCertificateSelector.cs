using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Server.Infrastructure.Security;

/// <summary>Gives the certificate a listener presents, asked at every TLS handshake so a new one applies at once.</summary>
public interface ITlsCertificateSelector
{
    /// <param name="owner">"panel" or the id of a coordinator.</param>
    X509Certificate2 GetCertificate(string owner);

    /// <summary>The certificate with its chain, for the handshake.</summary>
    SslStreamCertificateContext GetContext(string owner);
}

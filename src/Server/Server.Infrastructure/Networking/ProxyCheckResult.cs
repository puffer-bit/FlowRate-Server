using System.Security.Authentication;
using Server.Infrastructure.Coordinator.LinkPreviews;
using Server.Networking;

namespace Server.Infrastructure.Networking;

/// <summary>How one try of a service's route went, for an administrator setting up a proxy.</summary>
/// <param name="Route">The way the last request went; null when none was sent.</param>
/// <param name="Detail">What came back, such as the title of the page.</param>
/// <param name="Error">Why it failed, in words for the administrator.</param>
public sealed record ProxyCheckResult(bool Success, HttpRoute? Route, TimeSpan Elapsed, string? Detail, string? Error)
{
    public static string Describe(Exception exception)
    {
        if (RoutedHttpHandler.Find<Socks5Exception>(exception) is { } socks)
            return socks.Message;
        if (RoutedHttpHandler.Find<LinkPreviewRefusedException>(exception) != null)
            return "The address is not a public one, or not on port 80 or 443, so it is not fetched.";
        if (RoutedHttpHandler.Find<AuthenticationException>(exception) is { } tls)
            return $"The TLS handshake failed: {tls.Message}";
        if (exception is HttpRequestException { HttpRequestError: var error } http)
            return error switch
            {
                HttpRequestError.NameResolutionError => "The host name could not be looked up.",
                HttpRequestError.ConnectionError => $"No connection: {http.GetBaseException().Message}",
                HttpRequestError.SecureConnectionError => $"The TLS handshake failed: {http.GetBaseException().Message}",
                _ => http.GetBaseException().Message
            };
        if (exception is OperationCanceledException)
            return "Timed out.";
        return exception.GetBaseException().Message;
    }
}

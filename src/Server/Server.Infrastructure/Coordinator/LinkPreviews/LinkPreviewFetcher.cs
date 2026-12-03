using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Server.Application.Abstractions.LinkPreviews;
using Server.Infrastructure.Networking;
using Server.Networking;
using Shared.Validation;

namespace Server.Infrastructure.Coordinator.LinkPreviews;

/// <summary>
/// Fetches pages for previews from the public internet only. Each connection resolves the host itself
/// and connects to an address it has checked, so neither a host that resolves to a private address, nor
/// one that changes its answer between a check and the connection, nor a redirect reaches the server's
/// own networks. Every step has a time and size limit.
/// </summary>
/// <remarks>
/// Through the coordinator's SOCKS5 proxy the address is checked the same way and the proxy is asked for a tunnel
/// to exactly that address. Only with <see cref="ProxyRouteOptions.RemoteDns"/> does the proxy get the host name and
/// look it up itself; the address is then not checked.
/// </remarks>
public sealed class LinkPreviewFetcher : ILinkPreviewFetcher, IDisposable
{
    // Pages like those of YouTube put their meta tags after a megabyte of inline scripts; reading stops at the
    // end of the head, so most pages are read only that far
    public const int MaxPageBytes = 2 * 1024 * 1024;
    public const int MaxImageBytes = 5 * 1024 * 1024;
    public const int MaxRedirects = 3;

    // Smaller pictures are icons and tracking pixels rather than pictures of the page
    private const int MinImageSide = 50;
    private const int MinLargeImageWidth = 400;
    private const double MinLargeImageAspect = 1.3;

    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan ImageTimeout = TimeSpan.FromSeconds(8);
    // A straight try that fails and a tunnel through the proxy take longer than one connection
    private static readonly TimeSpan ProxiedPageTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ProxiedImageTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan DirectConnectTimeout = TimeSpan.FromSeconds(5);

    private const string UserAgent = "Mozilla/5.0 (compatible; FlowRateBot/1.0; link preview)";

    private readonly ILogger _logger;
    private readonly HttpClient _client;
    private readonly Func<ProxyRouteOptions> _route;

    public LinkPreviewFetcher(ILogger logger, HttpMessageHandler? handler = null)
        : this(logger, handler ?? CreateHandler(), () => ProxyRouteOptions.Direct)
    {
    }

    /// <param name="route">The coordinator's proxy route for previews, read on every request.</param>
    public LinkPreviewFetcher(ILogger logger, Func<ProxyRouteOptions> route)
        : this(logger, CreateRoutedHandler(route, new ProxyRouteLog(logger, "link previews")), route)
    {
    }

    private LinkPreviewFetcher(ILogger logger, HttpMessageHandler handler, Func<ProxyRouteOptions> route)
    {
        _logger = logger;
        _route = route;
        _client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = MaxImageBytes
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        _client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ru-RU,ru;q=0.9,en;q=0.8");
    }

    /// <summary>
    /// The handler every straight fetch goes through: no proxy, no redirects of its own and a connection only to
    /// public addresses on the allowed ports.
    /// </summary>
    public static SocketsHttpHandler CreateHandler() => CreateHandler(ConnectToPublicAddressAsync, DirectConnectTimeout);

    /// <summary>
    /// Straight or through the proxy as <paramref name="route"/> says; both ways check the address the same.
    /// </summary>
    public static RoutedHttpHandler CreateRoutedHandler(Func<ProxyRouteOptions> route, ProxyRouteLog? log = null) =>
        new(route, (way, options) => way == HttpRoute.Proxy && options.Proxy is { } proxy
            ? CreateHandler((context, token) => ConnectThroughProxyAsync(proxy, options.RemoteDns, context, token),
                ProxyHandlers.ProxyConnectTimeout)
            : CreateHandler(ConnectToPublicAddressAsync, options.EffectiveMode == ProxyMode.Fallback
                ? ProxyHandlers.FallbackConnectTimeout
                : DirectConnectTimeout))
        {
            FellBack = log == null ? null : log.FellBack,
            ProxyFailed = log == null ? null : log.ProxyFailed
        };

    private static SocketsHttpHandler CreateHandler(
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connect, TimeSpan connectTimeout) => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = connectTimeout,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        MaxResponseHeadersLength = 64,
        ConnectCallback = connect
    };

    private static async ValueTask<Stream> ConnectToPublicAddressAsync(SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var addresses = await ResolvePublicAsync(context.DnsEndPoint, cancellationToken);

        Exception? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception exception) when (exception is SocketException)
            {
                socket.Dispose();
                last = exception;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw last ?? new LinkPreviewRefusedException();
    }

    private static async ValueTask<Stream> ConnectThroughProxyAsync(Socks5Proxy proxy, bool remoteDns,
        SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var endpoint = context.DnsEndPoint;
        if (remoteDns && !IPAddress.TryParse(endpoint.Host, out _))
        {
            if (!PublicAddresses.IsAllowedPort(endpoint.Port))
                throw new LinkPreviewRefusedException();
            return await Socks5Client.ConnectAsync(proxy, endpoint.Host, endpoint.Port, cancellationToken);
        }

        var addresses = await ResolvePublicAsync(endpoint, cancellationToken);

        Socks5Exception? last = null;
        foreach (var address in addresses)
        {
            try
            {
                return await Socks5Client.ConnectAsync(proxy, address, endpoint.Port, cancellationToken);
            }
            // The proxy could not reach this address; another one of the host may do. A fault of the proxy
            // itself would be the same for every address
            catch (Socks5Exception exception) when (!exception.IsProxyFault)
            {
                last = exception;
            }
        }

        throw (Exception?)last ?? new LinkPreviewRefusedException();
    }

    /// <summary>The addresses of a host, when all of them are public and the port is allowed.</summary>
    private static async Task<IPAddress[]> ResolvePublicAsync(DnsEndPoint endpoint, CancellationToken cancellationToken)
    {
        if (!PublicAddresses.IsAllowedPort(endpoint.Port))
            throw new LinkPreviewRefusedException();

        var addresses = IPAddress.TryParse(endpoint.Host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(endpoint.Host, cancellationToken);

        // A host with any private address is refused as a whole: it is either misconfigured or a trap
        if (addresses.Length == 0 || !addresses.All(PublicAddresses.IsPublic))
            throw new LinkPreviewRefusedException();
        return addresses;
    }

    private bool IsRouted => _route().EffectiveMode != ProxyMode.Off;

    public async Task<FetchedLinkPreview?> FetchAsync(Uri url, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(IsRouted ? ProxiedPageTimeout : PageTimeout);

            using var response = await GetAsync(url, "text/html,application/xhtml+xml;q=0.9,*/*;q=0.1", timeout.Token);
            if (response == null || response.Content.Headers.ContentType?.MediaType is not ("text/html" or "application/xhtml+xml"))
                return null;

            var bytes = await ReadLimitedAsync(response.Content, MaxPageBytes, truncate: true, timeout.Token, untilHeadEnd: true);
            if (bytes == null)
                return null;

            var encoding = PageMetadata.EncodingOf(bytes, response.Content.Headers.ContentType?.CharSet);
            var page = PageMetadata.Parse(encoding.GetString(bytes));
            // Relative images are of the page the redirects ended at
            var pageUrl = response.RequestMessage?.RequestUri ?? url;

            var title = PageMetadata.Cut(page.Title, Limits.LinkPreviewTitleMaxLength);
            var description = PageMetadata.Cut(page.Description, Limits.LinkPreviewDescriptionMaxLength);
            if (title == null && description == null)
                return null;

            var siteName = PageMetadata.Cut(page.SiteName ?? SiteNameOf(pageUrl), Limits.LinkPreviewSiteNameMaxLength);
            var image = page.ImageUrl != null && Uri.TryCreate(pageUrl, page.ImageUrl, out var imageUrl)
                ? await FetchImageAsync(imageUrl, cancellationToken)
                : null;

            return new FetchedLinkPreview(siteName, title, description, image, image != null && IsLarge(page, image));
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Nothing of the reason goes further: whether an address answered is not for the user to learn
            _logger.LogDebug(exception, "Fetching a link preview failed.");
            return null;
        }
    }

    /// <summary>
    /// Fetches the page of an address the way a preview would, and tells how it went, for an administrator trying
    /// out a proxy. Unlike <see cref="FetchAsync"/> it says why it failed.
    /// </summary>
    public async Task<ProxyCheckResult> CheckAsync(Uri url, CancellationToken cancellationToken = default)
    {
        var started = TimeProvider.System.GetTimestamp();
        HttpRoute? route = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(IsRouted ? ProxiedPageTimeout : PageTimeout);

            using var response = await GetAsync(url, "text/html,application/xhtml+xml;q=0.9,*/*;q=0.1", timeout.Token,
                taken => route = taken);
            if (response == null)
                return Done(false, null, "The site did not answer with a page, or redirected too often or elsewhere.");

            if (response.Content.Headers.ContentType?.MediaType is not ("text/html" or "application/xhtml+xml"))
                return Done(false, null, "The address is not of a web page.");

            var bytes = await ReadLimitedAsync(response.Content, MaxPageBytes, truncate: true, timeout.Token, untilHeadEnd: true);
            var page = bytes == null
                ? null
                : PageMetadata.Parse(PageMetadata.EncodingOf(bytes, response.Content.Headers.ContentType?.CharSet).GetString(bytes));
            var title = PageMetadata.Cut(page?.Title ?? page?.Description, Limits.LinkPreviewTitleMaxLength);
            return title == null
                ? Done(false, null, "The page was fetched, but has nothing to show in a preview.")
                : Done(true, title, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Done(false, null, "Timed out.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Done(false, null, ProxyCheckResult.Describe(exception));
        }

        ProxyCheckResult Done(bool success, string? title, string? error) =>
            new(success, route, TimeProvider.System.GetElapsedTime(started), title, error);
    }

    private async Task<FetchedLinkImage?> FetchImageAsync(Uri url, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(IsRouted ? ProxiedImageTimeout : ImageTimeout);

            using var response = await GetAsync(url, "image/webp,image/png,image/jpeg,image/gif;q=0.9,*/*;q=0.1", timeout.Token);
            if (response == null)
                return null;

            var bytes = await ReadLimitedAsync(response.Content, MaxImageBytes, truncate: false, timeout.Token);
            if (bytes == null || !ImageHeader.TryRead(bytes, out var mimeType, out var width, out var height)
                || width < MinImageSide || height < MinImageSide)
                return null;

            return new FetchedLinkImage(bytes, mimeType, width, height);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(exception, "Fetching the image of a link preview failed.");
            return null;
        }
    }

    /// <summary>
    /// GET with redirects followed here, so that every address on the way is checked like the first.
    /// </summary>
    /// <returns>A successful response, or null.</returns>
    private async Task<HttpResponseMessage?> GetAsync(Uri url, string accept, CancellationToken cancellationToken,
        Action<HttpRoute>? routeTaken = null)
    {
        for (var redirects = 0; ; redirects++)
        {
            if (!IsFetchable(url))
                return null;

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd(accept);
            HttpResponseMessage response;
            try
            {
                response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            }
            finally
            {
                // Told on a failure too: which way failed is what a check is for
                if (routeTaken != null && request.Options.TryGetValue(RoutedHttpHandler.RouteKey, out var taken))
                    routeTaken(taken);
            }

            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                response.Dispose();
                if (redirects >= MaxRedirects || !Uri.TryCreate(url, location, out var next))
                    return null;
                url = next;
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                response.Dispose();
                return null;
            }

            return response;
        }
    }

    private static bool IsFetchable(Uri url) =>
        url.IsAbsoluteUri
        && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
        && url.UserInfo.Length == 0
        && PublicAddresses.IsAllowedPort(url.Port)
        && url.AbsoluteUri.Length <= Limits.UrlMaxLength;

    /// <param name="truncate">
    /// Whether the start of a longer body is enough. A page is read only for its head; an image must be whole.
    /// </param>
    /// <param name="untilHeadEnd">Stop once the head of a page has ended: what a preview needs is all in it.</param>
    private static async Task<byte[]?> ReadLimitedAsync(HttpContent content, int maxBytes, bool truncate,
        CancellationToken cancellationToken, bool untilHeadEnd = false)
    {
        if (content.Headers.ContentLength > maxBytes && !truncate)
            return null;

        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[Math.Clamp((int?)content.Headers.ContentLength ?? 64 * 1024, 4096, maxBytes)];
        var length = 0;
        while (true)
        {
            if (length == buffer.Length)
            {
                if (buffer.Length >= maxBytes)
                {
                    // One more byte tells a body of exactly the limit from a longer one
                    if (!truncate && await stream.ReadAsync(new byte[1], cancellationToken) > 0)
                        return null;
                    break;
                }
                Array.Resize(ref buffer, (int)Math.Min(maxBytes, buffer.Length * 2L));
            }

            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
            if (read == 0)
                break;
            length += read;

            // The tag may have begun in the bytes read before
            if (untilHeadEnd && HasHeadEnd(buffer.AsSpan(Math.Max(0, length - read - HeadEnd.Length), Math.Min(length, read + HeadEnd.Length))))
                break;
        }

        return length == 0 ? null : buffer[..length];
    }

    private static ReadOnlySpan<byte> HeadEnd => "</head"u8;

    private static bool HasHeadEnd(ReadOnlySpan<byte> bytes)
    {
        for (var at = bytes.IndexOf("</"u8); at >= 0 && at + HeadEnd.Length <= bytes.Length; )
        {
            if (System.Text.Ascii.EqualsIgnoreCase(bytes.Slice(at, HeadEnd.Length), HeadEnd))
                return true;
            var next = bytes[(at + 2)..].IndexOf("</"u8);
            at = next < 0 ? -1 : at + 2 + next;
        }
        return false;
    }

    private static bool IsLarge(PageMetadata page, FetchedLinkImage image) => page.Card switch
    {
        "summary_large_image" => true,
        "summary" => false,
        _ => image.Width >= MinLargeImageWidth && image.Width >= image.Height * MinLargeImageAspect
    };

    private static string SiteNameOf(Uri url) =>
        url.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? url.Host[4..] : url.Host;

    public void Dispose() => _client.Dispose();
}

/// <summary>The address of a page or of a redirect is not a public one, or not on an allowed port.</summary>
public sealed class LinkPreviewRefusedException() : RouteRefusedException("The address is not allowed for link previews.");

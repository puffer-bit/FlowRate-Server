using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace Server.Infrastructure.Coordinator.WebClient;

public interface IWebClientHttpEndpoints
{
    /// <summary>Whether the coordinator serves the browser client now: turned on in its settings and installed.</summary>
    bool IsEnabled { get; }

    void Map(IEndpointRouteBuilder endpoints);
}

/// <summary>
/// The browser client on the port of the coordinator, at /app: the page and the WebSocket share the origin and the
/// certificate, so what opens the page connects as well. server.json tells the page which server it is on, by the
/// address it was opened with. Off in the settings, or not in the image, /app is not there (404).
/// </summary>
public sealed class WebClientHttpEndpoints(WebClientFiles files, Func<bool> isTurnedOn, Func<int> port)
    : IWebClientHttpEndpoints
{
    public const string Path = "/app";

    private static readonly FileExtensionContentTypeProvider ContentTypes = CreateContentTypes();

    public bool IsEnabled => isTurnedOn() && files.IsInstalled;

    public void Map(IEndpointRouteBuilder endpoints)
    {
        // The page loads its files relative to itself, so it needs the slash
        endpoints.MapGet(Path, () => IsEnabled ? Results.Redirect(Path + "/") : Results.NotFound());
        endpoints.MapGet(Path + "/server.json", (HttpContext context) => IsEnabled ? ServerOf(context) : Results.NotFound());
        endpoints.MapGet(Path + "/{**file}", (HttpContext context, string? file) => IsEnabled ? Serve(context, file) : Results.NotFound());
    }

    private IResult ServerOf(HttpContext context)
    {
        NoStore(context);
        return Results.Json(new { host = context.Request.Host.Host, port = port() });
    }

    private IResult Serve(HttpContext context, string? file)
    {
        var name = string.IsNullOrEmpty(file) || file.EndsWith('/') ? (file ?? "") + "index.html" : file;
        var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(files.Directory, name));
        // Nothing outside the folder of the client, whatever the path says
        if (!path.StartsWith(files.Directory + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || !File.Exists(path))
            return Results.NotFound();

        if (!ContentTypes.TryGetContentType(path, out var contentType))
            contentType = "application/octet-stream";

        // The build puts a Brotli and a gzip copy beside every file: sent as they are, nothing is compressed here
        var served = path;
        string? encoding = null;
        var accepted = context.Request.Headers.AcceptEncoding.ToString();
        if (!path.EndsWith(".br", StringComparison.Ordinal) && !path.EndsWith(".gz", StringComparison.Ordinal))
        {
            if (accepted.Contains("br", StringComparison.OrdinalIgnoreCase) && File.Exists(path + ".br"))
                (served, encoding) = (path + ".br", "br");
            else if (accepted.Contains("gzip", StringComparison.OrdinalIgnoreCase) && File.Exists(path + ".gz"))
                (served, encoding) = (path + ".gz", "gzip");
        }

        var headers = context.Response.Headers;
        headers.Vary = HeaderNames.AcceptEncoding;
        if (encoding != null)
            headers.ContentEncoding = encoding;
        // Checked on every load: the files change with the server, and an unchanged one costs a 304
        headers.CacheControl = "no-cache";

        var info = new FileInfo(served);
        var tag = new EntityTagHeaderValue($"\"{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}{encoding}\"");
        return Results.File(served, contentType, lastModified: info.LastWriteTimeUtc, entityTag: tag,
            enableRangeProcessing: encoding == null);
    }

    private static void NoStore(HttpContext context) => context.Response.Headers.CacheControl = "no-store";

    private static FileExtensionContentTypeProvider CreateContentTypes()
    {
        var provider = new FileExtensionContentTypeProvider();
        provider.Mappings[".wasm"] = "application/wasm";
        provider.Mappings[".dat"] = "application/octet-stream";
        provider.Mappings[".blat"] = "application/octet-stream";
        provider.Mappings[".webcil"] = "application/octet-stream";
        provider.Mappings[".pdb"] = "application/octet-stream";
        provider.Mappings[".map"] = "application/json";
        provider.Mappings[".mjs"] = "text/javascript";
        provider.Mappings[".js"] = "text/javascript";
        return provider;
    }
}

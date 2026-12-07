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
        endpoints.MapGet(Path + "/server.json", (HttpContext context) => IsEnabled ? ServerOf(context) : Results.NotFound());
        // Routing takes /app and /app/ for the same path, so one endpoint tells them apart. The page loads its files
        // relative to itself, so it needs the slash
        endpoints.MapGet(Path + "/{**file}", (HttpContext context, string? file) =>
            !IsEnabled ? Results.NotFound()
            : context.Request.Path.Value == Path ? Results.Redirect(Path + "/")
            : Serve(context, file));
    }

    private IResult ServerOf(HttpContext context)
    {
        NoStore(context);
        return Results.Json(new { host = context.Request.Host.Host, port = port() });
    }

    private IResult Serve(HttpContext context, string? file)
    {
        var name = string.IsNullOrEmpty(file) || file.EndsWith('/') ? (file ?? "") + "index.html" : file;
        // Only the files of the client, looked up by name: nothing outside its folder, whatever the path says
        if (files.Find(name) is not { } path)
            return Results.NotFound();

        if (!ContentTypes.TryGetContentType(path, out var contentType))
            contentType = "application/octet-stream";

        // The build puts a Brotli and a gzip copy beside every file: sent as they are, nothing is compressed here
        var served = path;
        string? encoding = null;
        var accepted = context.Request.Headers.AcceptEncoding.ToString();
        if (!name.EndsWith(".br", StringComparison.Ordinal) && !name.EndsWith(".gz", StringComparison.Ordinal))
        {
            if (accepted.Contains("br", StringComparison.OrdinalIgnoreCase) && files.Find(name + ".br") is { } brotli)
                (served, encoding) = (brotli, "br");
            else if (accepted.Contains("gzip", StringComparison.OrdinalIgnoreCase) && files.Find(name + ".gz") is { } gzip)
                (served, encoding) = (gzip, "gzip");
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

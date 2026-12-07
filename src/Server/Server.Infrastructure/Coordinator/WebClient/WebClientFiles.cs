using System.Text.Json;

namespace Server.Infrastructure.Coordinator.WebClient;

/// <summary>
/// The browser client the image was built with: the static site of FlowRateClient-&lt;version&gt;-web.zip, unpacked
/// into Web/wwwroot/app by the web stage of the Dockerfile (web-client.json names the release). Every coordinator
/// that has it turned on serves these files at /app. A build without a web client has no such folder.
/// </summary>
public sealed class WebClientFiles(string directory)
{
    public string Directory { get; } = Path.GetFullPath(directory);

    public bool IsInstalled => File.Exists(Path.Combine(Directory, "index.html"));

    /// <summary>The version of the client, from the version.json its build put in; null when it has none.</summary>
    public string? Version
    {
        get
        {
            try
            {
                using var stream = File.OpenRead(Path.Combine(Directory, "version.json"));
                using var document = JsonDocument.Parse(stream);
                return document.RootElement.TryGetProperty("version", out var version) ? version.GetString() : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
                                                  or InvalidOperationException)
            {
                return null;
            }
        }
    }
}

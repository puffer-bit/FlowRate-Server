using System.ComponentModel.DataAnnotations;
using Server.Networking;

namespace Server.PushRelay;

public class RelayOptions : IValidatableObject
{
    public const string SectionName = "Relay";

    [Required]
    public string ServiceAccountPath { get; set; } = "";

    [Range(1, 1_000_000)]
    public int RequestsPerMinutePerAddress { get; set; } = 600;

    [Range(1, 1_000_000)]
    public int RequestsPerMinutePerToken { get; set; } = 60;

    public bool TrustForwardedHeaders { get; set; }

    /// <summary>A SOCKS5 proxy for the requests to FCM, as <c>socks5://user:password@host:1080</c>; empty for none.</summary>
    public string? Proxy { get; set; }

    /// <summary>When requests to FCM go through <see cref="Proxy"/>.</summary>
    public ProxyMode ProxyMode { get; set; } = ProxyMode.Off;

    /// <summary>How requests to FCM go; straight when no proxy is set or the mode is off.</summary>
    public ProxyRouteOptions ToRouteOptions() =>
        ProxyMode != ProxyMode.Off && Socks5Proxy.TryParse(Proxy, out var proxy, out _)
            ? new ProxyRouteOptions(ProxyMode, proxy)
            : ProxyRouteOptions.Direct;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!string.IsNullOrWhiteSpace(ServiceAccountPath) && !File.Exists(ServiceAccountPath))
            yield return new ValidationResult($"The service account key '{ServiceAccountPath}' does not exist.",
                [nameof(ServiceAccountPath)]);

        if (!Enum.IsDefined(ProxyMode))
            yield return new ValidationResult("ProxyMode must be Off, Fallback or Always.", [nameof(ProxyMode)]);

        if (!string.IsNullOrWhiteSpace(Proxy) && !Socks5Proxy.TryParse(Proxy, out _, out var error))
            yield return new ValidationResult($"Proxy: {error}", [nameof(Proxy)]);
        else if (ProxyMode != ProxyMode.Off && string.IsNullOrWhiteSpace(Proxy))
            yield return new ValidationResult("ProxyMode needs a Proxy.", [nameof(Proxy)]);
    }
}

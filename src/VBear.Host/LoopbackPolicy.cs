using Microsoft.Extensions.Configuration;

namespace VBear.Host;

/// <summary>Thrown when the configured listen addresses would expose the Host beyond 127.0.0.1.</summary>
public sealed class ListenAddressException(string message) : Exception(message);

/// <summary>
/// Fail-closed listen policy: the Host (API, SignalR hub, static UI) only ever listens on
/// 127.0.0.1. Anything else, whatever way it was configured, refuses to start.
/// </summary>
public static class LoopbackPolicy
{
    public const string DefaultUrl = "http://127.0.0.1:0";
    private const string AllowedHost = "127.0.0.1";

    /// <summary>
    /// Reads every place a listen address can come from (urls = ASPNETCORE_URLS / DOTNET_URLS / --urls /
    /// appsettings, Kestrel:Endpoints:*:Url, http_ports / https_ports) and returns the URLs to bind.
    /// Throws <see cref="ListenAddressException"/> if any of them is not 127.0.0.1.
    /// </summary>
    public static IReadOnlyList<string> Resolve(IConfiguration config)
    {
        // http_ports / https_ports bind every interface: never allowed.
        foreach (var key in new[] { "http_ports", "https_ports" })
        {
            if (!string.IsNullOrWhiteSpace(config[key]))
                throw new ListenAddressException(
                    $"'{key}' binds all network interfaces; VBear only listens on {AllowedHost}.");
        }

        var urls = Split(config["urls"]).ToList();
        foreach (var endpoint in config.GetSection("Kestrel:Endpoints").GetChildren())
        {
            var url = endpoint["Url"];
            if (string.IsNullOrWhiteSpace(url))
                throw new ListenAddressException(
                    $"Kestrel endpoint '{endpoint.Key}' has no Url; refusing to guess where it would listen.");
            urls.AddRange(Split(url));
        }

        if (urls.Count == 0) return [DefaultUrl];

        foreach (var url in urls) EnsureLoopback(url);
        return urls;
    }

    /// <summary>Checks addresses actually bound by the server (defence in depth, after Start).</summary>
    public static void EnsureLoopbackOnly(IEnumerable<string> boundUrls)
    {
        foreach (var url in boundUrls) EnsureLoopback(url);
    }

    public static bool IsLoopbackUrl(string url) => HostOf(url) == AllowedHost;

    private static void EnsureLoopback(string url)
    {
        if (!IsLoopbackUrl(url))
            throw new ListenAddressException(
                $"Refusing to listen on '{url}': VBear only listens on {AllowedHost}.");
    }

    private static IEnumerable<string> Split(string? value) =>
        (value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Host part of "scheme://host:port/..."; null for anything else (unix:, "+", "*" are rejected by the caller).</summary>
    private static string? HostOf(string url)
    {
        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd <= 0) return null;
        var rest = url[(schemeEnd + 3)..];
        var slash = rest.IndexOf('/');
        if (slash >= 0) rest = rest[..slash];
        if (rest.StartsWith('[')) return null; // IPv6 literal: not 127.0.0.1
        var colon = rest.LastIndexOf(':');
        return colon >= 0 ? rest[..colon] : rest;
    }
}

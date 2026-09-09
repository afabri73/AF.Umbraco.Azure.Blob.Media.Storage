using System;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Configuration;

/// <summary>
/// Resolves the single Azure Blob prefix used by both the ImageSharp cache and cache-retention cleanup.
/// </summary>
internal static class AzureBlobCachePath
{
    /// <summary>
    /// Gets the cache prefix used when no explicit ImageSharp container root is configured.
    /// </summary>
    internal const string DefaultRootPath = "cache";

    /// <summary>
    /// Normalizes a configured container root and falls back to <c>cache</c> when it is empty.
    /// </summary>
    /// <param name="configuredRootPath">The optional root path read from the named ImageSharp filesystem options.</param>
    /// <returns>A normalized root without leading or trailing separators.</returns>
    internal static string Resolve(string? configuredRootPath)
    {
        if (string.IsNullOrWhiteSpace(configuredRootPath))
        {
            return DefaultRootPath;
        }

        string normalizedRootPath = configuredRootPath
            .Trim()
            .Trim('/')
            .Replace("\\", "/", StringComparison.Ordinal);

        return string.IsNullOrWhiteSpace(normalizedRootPath)
            ? DefaultRootPath
            : normalizedRootPath;
    }

    /// <summary>
    /// Produces the Azure Blob listing prefix for a configured ImageSharp cache root.
    /// </summary>
    /// <param name="configuredRootPath">The optional cache root.</param>
    /// <returns>The normalized cache root with one trailing separator.</returns>
    internal static string ToListingPrefix(string? configuredRootPath) => $"{Resolve(configuredRootPath)}/";
}

using AF.Umbraco.Azure.Blob.Media.Storage.Configuration;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Tests;

/// <summary>
/// Verifies that ImageSharp and cache retention resolve the same isolated Azure Blob prefix.
/// </summary>
public sealed class AzureBlobCachePathTests
{
    /// <summary>
    /// Verifies fallback and separator normalization for supported cache-root inputs.
    /// </summary>
    /// <param name="configuredRootPath">The configured ImageSharp container root.</param>
    /// <param name="expectedRootPath">The normalized effective root.</param>
    [Theory]
    [InlineData(null, "cache")]
    [InlineData("", "cache")]
    [InlineData(" / ", "cache")]
    [InlineData("cache", "cache")]
    [InlineData("/cache/", "cache")]
    [InlineData(@"tenant-a\images\cache", "tenant-a/images/cache")]
    [InlineData(" tenant-a/cache/ ", "tenant-a/cache")]
    public void Resolve_NormalizesConfiguredRoot(string? configuredRootPath, string expectedRootPath)
    {
        string result = AzureBlobCachePath.Resolve(configuredRootPath);

        Assert.Equal(expectedRootPath, result);
    }

    /// <summary>
    /// Verifies that blob enumeration receives exactly one normalized trailing separator.
    /// </summary>
    [Fact]
    public void ToListingPrefix_ConfiguredRoot_ReturnsSingleScopedPrefix()
    {
        string result = AzureBlobCachePath.ToListingPrefix("/tenant-a/cache/");

        Assert.Equal("tenant-a/cache/", result);
    }
}

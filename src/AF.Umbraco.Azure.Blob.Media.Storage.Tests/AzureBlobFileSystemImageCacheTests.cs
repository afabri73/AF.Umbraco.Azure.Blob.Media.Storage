using Azure;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using SixLabors.ImageSharp.Web;
using SixLabors.ImageSharp.Web.Caching;
using SixLabors.ImageSharp.Web.Resolvers;
using Umbraco.StorageProviders.AzureBlob.ImageSharp;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Tests;

/// <summary>
/// Verifies the Azure Blob ImageSharp cache contract used by package composition.
/// </summary>
public sealed class AzureBlobFileSystemImageCacheTests
{
    /// <summary>
    /// Verifies write, overwrite, existence, and read behavior under the configured cache root.
    /// </summary>
    [Fact]
    public async Task SetAndGetAsync_ExistingKey_OverwritesAndReadsLatestContent()
    {
        RecordingBlobContainerClient containerClient = new();
        IImageCache imageCache = new AzureBlobFileSystemImageCache(containerClient, "tenant-a/cache");
        ImageCacheMetadata metadata = CreateMetadata("image/jpeg", 6);

        await imageCache.SetAsync("path/image.jpg", CreateStream("first"), metadata);
        await imageCache.SetAsync("path/image.jpg", CreateStream("second"), metadata);
        IImageCacheResolver? resolver = await imageCache.GetAsync("path/image.jpg");

        Assert.NotNull(resolver);
        await using Stream content = await resolver.OpenReadAsync();
        using StreamReader reader = new(content);
        Assert.Equal("second", await reader.ReadToEndAsync());
        RecordingBlobClient blobClient = Assert.Single(containerClient.BlobClients).Value;
        Assert.Equal("tenant-a/cache/path/image.jpg", blobClient.BlobName);
        Assert.Equal(2, blobClient.UploadCallCount);
        Assert.True(blobClient.UploadedMetadata.ContainsKey("CT"));
    }

    /// <summary>
    /// Verifies that a missing cache blob returns no resolver.
    /// </summary>
    [Fact]
    public async Task GetAsync_MissingKey_ReturnsNull()
    {
        RecordingBlobContainerClient containerClient = new();
        IImageCache imageCache = new AzureBlobFileSystemImageCache(containerClient, "cache");

        IImageCacheResolver? resolver = await imageCache.GetAsync("missing.jpg");

        Assert.Null(resolver);
        Assert.Equal("cache/missing.jpg", Assert.Single(containerClient.BlobClients).Value.BlobName);
    }

    /// <summary>
    /// Verifies that Azure authorization failures remain visible to the ImageSharp pipeline.
    /// </summary>
    [Fact]
    public async Task GetAsync_AzureReturnsForbidden_PropagatesRequestFailedException()
    {
        RecordingBlobContainerClient containerClient = new();
        RecordingBlobClient blobClient = containerClient.GetOrCreate("cache/forbidden.jpg");
        RequestFailedException forbidden = new(403, "Forbidden", "AuthorizationPermissionMismatch", null);
        blobClient.ExceptionToThrow = forbidden;
        IImageCache imageCache = new AzureBlobFileSystemImageCache(containerClient, "cache");

        RequestFailedException exception = await Assert.ThrowsAsync<RequestFailedException>(
            () => imageCache.GetAsync("forbidden.jpg"));

        Assert.Same(forbidden, exception);
        Assert.Equal(403, exception.Status);
    }

    private static ImageCacheMetadata CreateMetadata(string contentType, long contentLength) =>
        new(
            sourceLastWriteTimeUtc: DateTime.UtcNow.AddMinutes(-1),
            cacheLastWriteTimeUtc: DateTime.UtcNow,
            contentType: contentType,
            cacheControlMaxAge: TimeSpan.FromHours(1),
            contentLength: contentLength);

    private static MemoryStream CreateStream(string value) =>
        new(System.Text.Encoding.UTF8.GetBytes(value));

    private sealed class RecordingBlobContainerClient : BlobContainerClient
    {
        public Dictionary<string, RecordingBlobClient> BlobClients { get; } = new(StringComparer.Ordinal);

        public RecordingBlobClient GetOrCreate(string blobName)
        {
            if (!BlobClients.TryGetValue(blobName, out RecordingBlobClient? blobClient))
            {
                blobClient = new RecordingBlobClient(blobName);
                BlobClients.Add(blobName, blobClient);
            }

            return blobClient;
        }

        public override BlobClient GetBlobClient(string blobName) => GetOrCreate(blobName);
    }

    private sealed class RecordingBlobClient(string name) : BlobClient
    {
        private byte[]? _content;

        public string BlobName { get; } = name;

        public Exception? ExceptionToThrow { get; set; }

        public int UploadCallCount { get; private set; }

        public IReadOnlyDictionary<string, string> UploadedMetadata { get; private set; } =
            new Dictionary<string, string>(StringComparer.Ordinal);

        public override Task<Response<bool>> ExistsAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowWhenConfigured();
            return Task.FromResult(Response.FromValue(_content is not null, new TestResponse(_content is null ? 404 : 200)));
        }

        public override async Task<Response<BlobContentInfo>> UploadAsync(
            Stream content,
            BlobUploadOptions options,
            CancellationToken cancellationToken = default)
        {
            ThrowWhenConfigured();
            using MemoryStream buffer = new();
            await content.CopyToAsync(buffer, cancellationToken);
            _content = buffer.ToArray();
            UploadedMetadata = new Dictionary<string, string>(options.Metadata, StringComparer.Ordinal);
            UploadCallCount++;
            return Response.FromValue<BlobContentInfo>(null!, new TestResponse(201));
        }

        public override Task<Stream> OpenReadAsync(
            long position = 0,
            int? bufferSize = null,
            BlobRequestConditions? conditions = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowWhenConfigured();
            if (_content is null)
            {
                throw new RequestFailedException(404, "Blob not found", "BlobNotFound", null);
            }

            Stream stream = new MemoryStream(_content, writable: false);
            stream.Position = position;
            return Task.FromResult(stream);
        }

        private void ThrowWhenConfigured()
        {
            if (ExceptionToThrow is not null)
            {
                throw ExceptionToThrow;
            }
        }
    }

    private sealed class TestResponse(int status) : Response
    {
        public override int Status => status;

        public override string ReasonPhrase => string.Empty;

        public override Stream? ContentStream { get; set; }

        public override string ClientRequestId { get; set; } = string.Empty;

        public override void Dispose()
        {
        }

        protected override bool ContainsHeader(string name) => false;

        protected override IEnumerable<HttpHeader> EnumerateHeaders() => [];

        protected override bool TryGetHeader(
            string name,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value)
        {
            value = null;
            return false;
        }

        protected override bool TryGetHeaderValues(
            string name,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IEnumerable<string>? values)
        {
            values = null;
            return false;
        }
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AF.Umbraco.Azure.Blob.Media.Storage.Middlewares;
using Azure.Storage.Blobs;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Media;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Umbraco.StorageProviders.AzureBlob.IO;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Tests;

/// <summary>
/// Verifies the environment boundary for diagnostic HTTP endpoints.
/// </summary>
public sealed class AzureBlobSmokeTestsMiddlewareTests
{
    /// <summary>
    /// Verifies that assemblies compiled against the original public constructor can still resolve its exact signature.
    /// </summary>
    [Fact]
    public void PublicApi_LegacyTwoParameterConstructor_RemainsAvailable()
    {
        Type middlewareType = typeof(AzureBlobSmokeTestsMiddleware);

        var constructor = middlewareType.GetConstructor(
        [
            typeof(IAzureBlobFileSystemProvider),
            typeof(ILogger<AzureBlobSmokeTestsMiddleware>)
        ]);

        Assert.NotNull(constructor);
        Assert.True(constructor.IsPublic);
    }

    /// <summary>
    /// Verifies that the compatibility constructor resolves its new dependencies from the active request.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_LegacyConstructor_ResolvesEnvironmentFromRequestServices()
    {
        AzureBlobSmokeTestsMiddleware middleware = new(
            new GuardAzureBlobFileSystemProvider(),
            NullLogger<AzureBlobSmokeTestsMiddleware>.Instance);
        using ServiceProvider requestServices = new ServiceCollection()
            .AddSingleton<IHostEnvironment>(new TestHostEnvironment(Environments.Development))
            .AddSingleton<IRuntimeState>(new TestRuntimeState(RuntimeLevel.Run))
            .BuildServiceProvider();
        DefaultHttpContext context = new()
        {
            RequestServices = requestServices
        };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/smoke/health";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, _ => Task.CompletedTask);

        context.Response.Body.Position = 0;
        using StreamReader reader = new(context.Response.Body, Encoding.UTF8);
        Assert.Equal("{\"status\":\"ok\",\"runtimeLevel\":\"Run\"}", await reader.ReadToEndAsync());
    }

    /// <summary>
    /// Verifies that smoke routes remain unavailable outside the Development environment.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_ProductionEnvironment_DelegatesToNextMiddleware()
    {
        var middleware = new AzureBlobSmokeTestsMiddleware(
            new GuardAzureBlobFileSystemProvider(),
            new TestHostEnvironment(Environments.Production),
            new GuardHttpClientFactory(),
            NullLogger<AzureBlobSmokeTestsMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Path = "/smoke/health";
        bool nextInvoked = false;

        await middleware.InvokeAsync(context, _ =>
        {
            nextInvoked = true;
            return Task.CompletedTask;
        });

        Assert.True(nextInvoked);
    }

    /// <summary>
    /// Verifies that the liveness endpoint is available in Development without accessing storage.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_DevelopmentHealthRequest_ReturnsOkPayload()
    {
        var middleware = new AzureBlobSmokeTestsMiddleware(
            new GuardAzureBlobFileSystemProvider(),
            new TestHostEnvironment(Environments.Development),
            new GuardHttpClientFactory(),
            NullLogger<AzureBlobSmokeTestsMiddleware>.Instance);
        using ServiceProvider requestServices = new ServiceCollection()
            .AddSingleton<IRuntimeState>(new TestRuntimeState(RuntimeLevel.Run))
            .BuildServiceProvider();
        var context = new DefaultHttpContext
        {
            RequestServices = requestServices
        };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/smoke/health";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, _ => Task.CompletedTask);

        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        string responseBody = await reader.ReadToEndAsync();

        Assert.Equal("application/json", context.Response.ContentType);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("{\"status\":\"ok\",\"runtimeLevel\":\"Run\"}", responseBody);
    }

    /// <summary>
    /// Verifies that liveness reports a failure when Umbraco did not reach the running runtime level.
    /// The smoke routes answer from the pre-pipeline filter, so they stay reachable while Umbraco is
    /// stopped in a failed boot; without this check a host started against a database belonging to
    /// another major would report itself as healthy.
    /// </summary>
    /// <param name="runtimeLevel">A runtime level that must not be reported as healthy.</param>
    [Theory]
    [InlineData(RuntimeLevel.BootFailed)]
    [InlineData(RuntimeLevel.Upgrade)]
    [InlineData(RuntimeLevel.Install)]
    [InlineData(RuntimeLevel.Unknown)]
    public async Task InvokeAsync_DevelopmentHealthRequest_NonRunningRuntimeLevel_ReturnsServiceUnavailable(
        RuntimeLevel runtimeLevel)
    {
        var middleware = new AzureBlobSmokeTestsMiddleware(
            new GuardAzureBlobFileSystemProvider(),
            new TestHostEnvironment(Environments.Development),
            new GuardHttpClientFactory(),
            NullLogger<AzureBlobSmokeTestsMiddleware>.Instance);
        using ServiceProvider requestServices = new ServiceCollection()
            .AddSingleton<IRuntimeState>(new TestRuntimeState(runtimeLevel))
            .BuildServiceProvider();
        var context = new DefaultHttpContext
        {
            RequestServices = requestServices
        };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/smoke/health";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, _ => Task.CompletedTask);

        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        string responseBody = await reader.ReadToEndAsync();

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal($"{{\"status\":\"unavailable\",\"runtimeLevel\":\"{runtimeLevel}\"}}", responseBody);
    }

    /// <summary>
    /// Verifies that liveness fails closed when the runtime state service cannot be resolved at all.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_DevelopmentHealthRequest_MissingRuntimeState_ReturnsServiceUnavailable()
    {
        var middleware = new AzureBlobSmokeTestsMiddleware(
            new GuardAzureBlobFileSystemProvider(),
            new TestHostEnvironment(Environments.Development),
            new GuardHttpClientFactory(),
            NullLogger<AzureBlobSmokeTestsMiddleware>.Instance);
        using ServiceProvider requestServices = new ServiceCollection().BuildServiceProvider();
        var context = new DefaultHttpContext
        {
            RequestServices = requestServices
        };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/smoke/health";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, _ => Task.CompletedTask);

        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal("{\"status\":\"unavailable\",\"runtimeLevel\":\"Unknown\"}", await reader.ReadToEndAsync());
    }

    /// <summary>
    /// Verifies that the media smoke endpoint writes, reads, and deletes its temporary file.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_DevelopmentMediaUpload_WritesReadsAndDeletesTemporaryFile()
    {
        InMemoryAzureBlobFileSystem fileSystem = new();
        AzureBlobSmokeTestsMiddleware middleware = new(
            new SingleAzureBlobFileSystemProvider(fileSystem),
            new TestHostEnvironment(Environments.Development),
            new GuardHttpClientFactory(),
            NullLogger<AzureBlobSmokeTestsMiddleware>.Instance);
        DefaultHttpContext context = new();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/smoke/media-upload";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, _ => Task.CompletedTask);

        context.Response.Body.Position = 0;
        using StreamReader reader = new(context.Response.Body, Encoding.UTF8);
        string responseBody = await reader.ReadToEndAsync();
        Assert.Equal("application/json", context.Response.ContentType);
        Assert.Equal("{\"status\":\"ok\",\"exists\":true,\"content\":\"smoke-overwrite\"}", responseBody);
        Assert.True(fileSystem.LastAddOverrodeExistingFile);
        Assert.Equal(2, fileSystem.AddCallCount);
        Assert.Equal(1, fileSystem.DeleteCallCount);
        Assert.Empty(fileSystem.Files);
    }

    /// <summary>
    /// Verifies transformation query coverage, missing-media behavior, and original-file cleanup.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_DevelopmentImageTransform_ValidatesQueriesMissingMediaAndCleanup()
    {
        InMemoryAzureBlobFileSystem fileSystem = new();
        RecordingImageHandler imageHandler = new();
        RecordingImageUrlGenerator imageUrlGenerator = new();
        using HttpClient httpClient = new(imageHandler);
        using ServiceProvider requestServices = new ServiceCollection()
            .AddSingleton<IImageUrlGenerator>(imageUrlGenerator)
            .BuildServiceProvider();
        AzureBlobSmokeTestsMiddleware middleware = new(
            new SingleAzureBlobFileSystemProvider(fileSystem),
            new TestHostEnvironment(Environments.Development),
            new SingleHttpClientFactory(httpClient),
            NullLogger<AzureBlobSmokeTestsMiddleware>.Instance);
        DefaultHttpContext context = new()
        {
            RequestServices = requestServices
        };
        context.Request.Method = HttpMethods.Post;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost", 5017);
        context.Request.Path = "/smoke/image-transform";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, _ => Task.CompletedTask);

        context.Response.Body.Position = 0;
        using StreamReader reader = new(context.Response.Body, Encoding.UTF8);
        Assert.Equal(
            "{\"status\":\"ok\",\"transformations\":4,\"missingStatus\":404}",
            await reader.ReadToEndAsync());
        Assert.Collection(
            imageHandler.RequestUris.Take(4),
            uri => Assert.Equal("?width=1&token=smoke", uri.Query),
            uri => Assert.Equal("?height=1&token=smoke", uri.Query),
            uri => Assert.Equal("?width=1&height=1&mode=crop&token=smoke", uri.Query),
            uri => Assert.Equal("?width=1&v=smoke&token=smoke", uri.Query));
        Assert.All(imageHandler.RequestUris.Take(4), uri => Assert.Contains("token=smoke", uri.Query, StringComparison.Ordinal));
        Assert.Collection(
            imageUrlGenerator.Options,
            options => Assert.Equal(1, options.Width),
            options => Assert.Equal(1, options.Height),
            options => Assert.Equal(ImageCropMode.Crop, options.ImageCropMode),
            options => Assert.Equal("smoke", options.CacheBusterValue));
        Assert.Contains("/smoke/missing-", Assert.Single(imageHandler.RequestUris.Skip(4)).AbsolutePath, StringComparison.Ordinal);
        Assert.Equal(1, fileSystem.DeleteCallCount);
        Assert.Empty(fileSystem.Files);
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;

        public string ApplicationName { get; set; } = nameof(AzureBlobSmokeTestsMiddlewareTests);

        public string ContentRootPath { get; set; } = string.Empty;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class GuardAzureBlobFileSystemProvider : IAzureBlobFileSystemProvider
    {
        public IAzureBlobFileSystem GetFileSystem(string name) =>
            throw new InvalidOperationException($"Storage access was not expected for '{name}'.");
    }

    private sealed class GuardHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            throw new InvalidOperationException($"HTTP access was not expected for client '{name}'.");
    }

    private sealed class SingleHttpClientFactory(HttpClient httpClient) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            Assert.Equal("AFUABMS-Smoke", name);
            return httpClient;
        }
    }

    private sealed class RecordingImageHandler : HttpMessageHandler
    {
        public List<Uri> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri requestUri = Assert.IsType<Uri>(request.RequestUri);
            RequestUris.Add(requestUri);

            if (requestUri.AbsolutePath.Contains("/smoke/missing-", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            HttpResponseMessage response = new(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3])
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            return Task.FromResult(response);
        }
    }

    private sealed class RecordingImageUrlGenerator : IImageUrlGenerator
    {
        public IEnumerable<string> SupportedImageFileTypes => ["png"];

        public List<ImageUrlGenerationOptions> Options { get; } = [];

        public string? GetImageUrl(ImageUrlGenerationOptions options)
        {
            Options.Add(options);
            if (options.ImageUrl is null)
            {
                return null;
            }

            List<string> query = [];
            if (options.Width is int width)
            {
                query.Add($"width={width}");
            }

            if (options.Height is int height)
            {
                query.Add($"height={height}");
            }

            if (options.ImageCropMode is ImageCropMode cropMode)
            {
                query.Add($"mode={cropMode.ToString().ToLowerInvariant()}");
            }

            if (options.CacheBusterValue is string cacheBusterValue)
            {
                query.Add($"v={cacheBusterValue}");
            }

            query.Add("token=smoke");
            return $"{options.ImageUrl}?{string.Join("&", query)}";
        }
    }

    private sealed class SingleAzureBlobFileSystemProvider(IAzureBlobFileSystem fileSystem)
        : IAzureBlobFileSystemProvider
    {
        public IAzureBlobFileSystem GetFileSystem(string name)
        {
            Assert.Equal(AzureBlobFileSystemOptions.MediaFileSystemName, name);
            return fileSystem;
        }
    }

    private sealed class InMemoryAzureBlobFileSystem : IAzureBlobFileSystem
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

        public bool CanAddPhysical => false;

        public bool LastAddOverrodeExistingFile { get; private set; }

        public int AddCallCount { get; private set; }

        public int DeleteCallCount { get; private set; }

        public void AddFile(string path, Stream stream) => AddFile(path, stream, overrideIfExists: false);

        public void AddFile(string path, Stream stream, bool overrideIfExists)
        {
            if (!overrideIfExists && Files.ContainsKey(path))
            {
                throw new IOException($"File already exists: {path}");
            }

            using MemoryStream buffer = new();
            stream.CopyTo(buffer);
            Files[path] = buffer.ToArray();
            LastAddOverrodeExistingFile = overrideIfExists;
            AddCallCount++;
        }

        public void AddFile(string path, string physicalPath, bool overrideIfExists = true, bool copy = false) =>
            throw new NotSupportedException();

        public void DeleteDirectory(string path)
        {
        }

        public void DeleteDirectory(string path, bool recursive)
        {
        }

        public void DeleteFile(string path)
        {
            Files.Remove(path);
            DeleteCallCount++;
        }

        public bool DirectoryExists(string path) => false;

        public bool FileExists(string path) => Files.ContainsKey(path);

        public BlobClient GetBlobClient(string path) => throw new NotSupportedException();

        public DateTimeOffset GetCreated(string path) => DateTimeOffset.UtcNow;

        public IEnumerable<string> GetDirectories(string path) => [];

        public IEnumerable<string> GetFiles(string path) => Files.Keys;

        public IEnumerable<string> GetFiles(string path, string filter) => Files.Keys;

        public string GetFullPath(string path) => path;

        public DateTimeOffset GetLastModified(string path) => DateTimeOffset.UtcNow;

        public string GetRelativePath(string fullPathOrUrl) => fullPathOrUrl;

        public long GetSize(string path) => Files[path].LongLength;

        public string GetUrl(string? path) => path ?? string.Empty;

        public Stream OpenFile(string path) => new MemoryStream(Files[path], writable: false);
    }
}

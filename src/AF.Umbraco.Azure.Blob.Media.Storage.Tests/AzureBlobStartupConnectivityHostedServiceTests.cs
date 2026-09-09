using System.Diagnostics.CodeAnalysis;
using AF.Umbraco.Azure.Blob.Media.Storage.Bootstrap;
using Azure;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Umbraco.StorageProviders.AzureBlob.IO;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Tests;

/// <summary>
/// Verifies startup validation modes and Azure error propagation.
/// </summary>
public sealed class AzureBlobStartupConnectivityHostedServiceTests
{
    private const string MediaFileSystemName = "Media";
    private const string ImageSharpFileSystemName = "ImageSharp";

    /// <summary>
    /// Verifies that the default mode uses each provider-configured client factory.
    /// </summary>
    [Fact]
    public async Task StartAsync_DefaultMode_UsesConfiguredFactoriesAndEnsuresContainers()
    {
        RecordingBlobContainerClient mediaClient = new();
        RecordingBlobContainerClient imageSharpClient = new();
        AzureBlobStartupConnectivityHostedService service = CreateService(
            mediaClient,
            imageSharpClient);

        await service.StartAsync(CancellationToken.None);

        Assert.Equal(1, mediaClient.CreateIfNotExistsCallCount);
        Assert.Equal(1, imageSharpClient.CreateIfNotExistsCallCount);
        Assert.Equal(0, mediaClient.ExistsCallCount);
        Assert.Equal(0, imageSharpClient.ExistsCallCount);
    }

    /// <summary>
    /// Verifies that validate-only mode never attempts to create containers.
    /// </summary>
    [Fact]
    public async Task StartAsync_ValidateOnlyMode_ChecksExistenceWithoutCreatingContainers()
    {
        RecordingBlobContainerClient mediaClient = new();
        RecordingBlobContainerClient imageSharpClient = new();
        AzureBlobStartupConnectivityHostedService service = CreateService(
            mediaClient,
            imageSharpClient,
            startupMode: "ValidateOnly");

        await service.StartAsync(CancellationToken.None);

        Assert.Equal(1, mediaClient.ExistsCallCount);
        Assert.Equal(1, imageSharpClient.ExistsCallCount);
        Assert.Equal(0, mediaClient.CreateIfNotExistsCallCount);
        Assert.Equal(0, imageSharpClient.CreateIfNotExistsCallCount);
    }

    /// <summary>
    /// Verifies that a missing container blocks startup in validate-only mode.
    /// </summary>
    [Fact]
    public async Task StartAsync_ValidateOnlyModeAndMissingContainer_ThrowsInvalidOperationException()
    {
        RecordingBlobContainerClient mediaClient = new() { ContainerExists = false };
        AzureBlobStartupConnectivityHostedService service = CreateService(
            mediaClient,
            new RecordingBlobContainerClient(),
            startupMode: "ValidateOnly");

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StartAsync(CancellationToken.None));

        Assert.Contains("does not exist", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies that an authorization failure remains visible to the host and is not converted to a missing-container result.
    /// </summary>
    [Fact]
    public async Task StartAsync_AzureReturnsForbidden_PropagatesRequestFailedException()
    {
        RequestFailedException forbidden = new(403, "Forbidden", "AuthorizationPermissionMismatch", null);
        RecordingBlobContainerClient mediaClient = new() { ExceptionToThrow = forbidden };
        AzureBlobStartupConnectivityHostedService service = CreateService(
            mediaClient,
            new RecordingBlobContainerClient(),
            startupMode: "ValidateOnly");

        RequestFailedException exception = await Assert.ThrowsAsync<RequestFailedException>(
            () => service.StartAsync(CancellationToken.None));

        Assert.Same(forbidden, exception);
        Assert.Equal(403, exception.Status);
    }

    /// <summary>
    /// Verifies that a provider timeout remains visible to the host and blocks startup.
    /// </summary>
    [Fact]
    public async Task StartAsync_AzureRequestTimesOut_PropagatesRequestFailedException()
    {
        RequestFailedException timeout = new(408, "Operation timed out", "OperationTimedOut", null);
        RecordingBlobContainerClient mediaClient = new() { ExceptionToThrow = timeout };
        AzureBlobStartupConnectivityHostedService service = CreateService(
            mediaClient,
            new RecordingBlobContainerClient(),
            startupMode: "ValidateOnly");

        RequestFailedException exception = await Assert.ThrowsAsync<RequestFailedException>(
            () => service.StartAsync(CancellationToken.None));

        Assert.Same(timeout, exception);
        Assert.Equal(408, exception.Status);
    }

    /// <summary>
    /// Verifies that unsupported startup modes are rejected before contacting storage.
    /// </summary>
    [Fact]
    public async Task StartAsync_InvalidStartupMode_ThrowsInvalidOperationException()
    {
        RecordingBlobContainerClient mediaClient = new();
        AzureBlobStartupConnectivityHostedService service = CreateService(
            mediaClient,
            new RecordingBlobContainerClient(),
            startupMode: "ProvisionEverything");

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StartAsync(CancellationToken.None));

        Assert.Contains("Invalid Azure Blob startup mode", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, mediaClient.CreateIfNotExistsCallCount);
        Assert.Equal(0, mediaClient.ExistsCallCount);
    }

    /// <summary>
    /// Verifies that missing required storage settings block startup before a client is created.
    /// </summary>
    [Fact]
    public async Task StartAsync_MissingContainerName_ThrowsInvalidOperationException()
    {
        RecordingBlobContainerClient mediaClient = new();
        AzureBlobStartupConnectivityHostedService service = CreateService(
            mediaClient,
            new RecordingBlobContainerClient(),
            mediaContainerName: string.Empty);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StartAsync(CancellationToken.None));

        Assert.Contains("ContainerName", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, mediaClient.CreateIfNotExistsCallCount);
    }

    /// <summary>
    /// Verifies that startup cancellation is propagated immediately.
    /// </summary>
    [Fact]
    public async Task StartAsync_Cancelled_PropagatesCancellation()
    {
        AzureBlobStartupConnectivityHostedService service = CreateService(
            new RecordingBlobContainerClient(),
            new RecordingBlobContainerClient(),
            startupMode: "ValidateOnly");
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.StartAsync(cancellation.Token));
    }

    private static AzureBlobStartupConnectivityHostedService CreateService(
        RecordingBlobContainerClient mediaClient,
        RecordingBlobContainerClient imageSharpClient,
        string? startupMode = null,
        string mediaContainerName = "media")
    {
        Dictionary<string, string?> settings = new()
        {
            ["Umbraco:Storage:AzureBlob:Media:ConnectionString"] = "https://account.blob.core.windows.net",
            ["Umbraco:Storage:AzureBlob:Media:ContainerName"] = mediaContainerName,
            ["Umbraco:Storage:AzureBlob:ImageSharp:ConnectionString"] = "https://account.blob.core.windows.net",
            ["Umbraco:Storage:AzureBlob:ImageSharp:ContainerName"] = "cache"
        };

        if (startupMode is not null)
        {
            settings["Umbraco:Storage:AzureBlob:Startup:Mode"] = startupMode;
        }

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        Dictionary<string, AzureBlobFileSystemOptions> namedOptions = new(StringComparer.Ordinal)
        {
            [MediaFileSystemName] = CreateOptions(mediaContainerName, mediaClient),
            [ImageSharpFileSystemName] = CreateOptions("cache", imageSharpClient)
        };

        return new AzureBlobStartupConnectivityHostedService(
            configuration,
            new NamedOptionsMonitor<AzureBlobFileSystemOptions>(namedOptions),
            NullLogger<AzureBlobStartupConnectivityHostedService>.Instance);
    }

    private static AzureBlobFileSystemOptions CreateOptions(
        string containerName,
        BlobContainerClient containerClient)
    {
        AzureBlobFileSystemOptions options = new()
        {
            ConnectionString = "https://account.blob.core.windows.net",
            ContainerName = containerName,
            VirtualPath = "~/media"
        };
        options.TryCreateBlobContainerClientUsingUri(_ => containerClient);
        return options;
    }

    private sealed class RecordingBlobContainerClient : BlobContainerClient
    {
        public bool ContainerExists { get; init; } = true;

        public Exception? ExceptionToThrow { get; init; }

        public int CreateIfNotExistsCallCount { get; private set; }

        public int ExistsCallCount { get; private set; }

        public override Task<Response<BlobContainerInfo>> CreateIfNotExistsAsync(
            PublicAccessType publicAccessType = PublicAccessType.None,
            IDictionary<string, string>? metadata = null,
            BlobContainerEncryptionScopeOptions? encryptionScopeOptions = null,
            CancellationToken cancellationToken = default)
        {
            CreateIfNotExistsCallCount++;
            cancellationToken.ThrowIfCancellationRequested();
            ThrowWhenConfigured();
            return Task.FromResult(Response.FromValue<BlobContainerInfo>(null!, new TestResponse(200)));
        }

        public override Task<Response<bool>> ExistsAsync(CancellationToken cancellationToken = default)
        {
            ExistsCallCount++;
            cancellationToken.ThrowIfCancellationRequested();
            ThrowWhenConfigured();
            return Task.FromResult(Response.FromValue(ContainerExists, new TestResponse(ContainerExists ? 200 : 404)));
        }

        private void ThrowWhenConfigured()
        {
            if (ExceptionToThrow is not null)
            {
                throw ExceptionToThrow;
            }
        }
    }

    private sealed class NamedOptionsMonitor<TOptions>(IReadOnlyDictionary<string, TOptions> namedOptions)
        : IOptionsMonitor<TOptions>
    {
        public TOptions CurrentValue => Get(Options.DefaultName);

        public TOptions Get(string? name)
        {
            string resolvedName = name ?? Options.DefaultName;
            return namedOptions.TryGetValue(resolvedName, out TOptions? value)
                ? value
                : throw new InvalidOperationException($"No options are registered with name '{resolvedName}'.");
        }

        public IDisposable? OnChange(Action<TOptions, string?> listener) => null;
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

        protected override bool TryGetHeader(string name, [NotNullWhen(true)] out string? value)
        {
            value = null;
            return false;
        }

        protected override bool TryGetHeaderValues(
            string name,
            [NotNullWhen(true)] out IEnumerable<string>? values)
        {
            values = null;
            return false;
        }
    }
}

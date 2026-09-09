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
/// Verifies bounded, coordinated ImageSharp cache-retention behavior.
/// </summary>
public sealed class AzureBlobCacheRetentionCleanupHostedServiceTests
{
    /// <summary>
    /// Verifies that retention settings are clamped to safe operational bounds.
    /// </summary>
    [Fact]
    public void ResolveSettings_OutOfRangeLimits_ClampsValues()
    {
        RecordingBlobContainerClient containerClient = new([]);
        AzureBlobCacheRetentionCleanupHostedService service = CreateService(
            containerClient,
            new RecordingLeaseCoordinator(),
            new Dictionary<string, string?>
            {
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:Enabled"] = "true",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:NumberOfDays"] = int.MinValue.ToString(),
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:MaxBlobsPerSweep"] = "0",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:SweepJitterSeconds"] = "99999"
            });

        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = service.ResolveSettings();

        Assert.True(settings.Enabled);
        Assert.Equal(TimeSpan.FromDays(1), settings.MaxAge);
        Assert.Equal(1, settings.MaxBlobsPerSweep);
        Assert.Equal(3600, settings.SweepJitterSeconds);
        Assert.Equal("cache", settings.ContainerRootPath);
    }

    /// <summary>
    /// Verifies that the largest integer retention age is safe in both enabled and disabled modes.
    /// </summary>
    /// <param name="enabled">Whether normal retention cleanup is enabled.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolveSettings_MaximumNumberOfDays_ClampsWithoutOverflow(bool enabled)
    {
        RecordingBlobContainerClient containerClient = new([]);
        AzureBlobCacheRetentionCleanupHostedService service = CreateService(
            containerClient,
            new RecordingLeaseCoordinator(),
            new Dictionary<string, string?>
            {
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:Enabled"] = enabled.ToString(),
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:NumberOfDays"] = int.MaxValue.ToString()
            });

        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = service.ResolveSettings();

        Assert.Equal(enabled, settings.Enabled);
        Assert.Equal(
            TimeSpan.FromDays(AzureBlobCacheRetentionCleanupHostedService.MaximumRetentionDays),
            settings.MaxAge);
    }

    /// <summary>
    /// Verifies that a sweep deletes expired entries, preserves its lease blob, and continues after an Azure deletion failure.
    /// </summary>
    [Fact]
    public async Task CleanupExpiredCacheIfNeededAsync_ExpiredBlobs_DeletesEligibleEntriesAndContinuesAfterFailure()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        RecordingBlobContainerClient containerClient = new(
        [
            CreateBlob("cache/.af-cache-retention.lock", now.AddDays(-30)),
            CreateBlob("cache/expired-deleted.jpg", now.AddDays(-10)),
            CreateBlob("cache/fresh.jpg", now.AddMinutes(-5)),
            CreateBlob("cache/expired-failed.jpg", now.AddDays(-10)),
            CreateBlob("cache/expired-after-failure.jpg", now.AddDays(-10))
        ]);
        containerClient.FailingBlobNames.Add("cache/expired-failed.jpg");
        RecordingLeaseCoordinator leaseCoordinator = new();
        AzureBlobCacheRetentionCleanupHostedService service = CreateService(containerClient, leaseCoordinator);
        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = new(
            Enabled: true,
            ContainerName: "cache-container",
            ContainerRootPath: "cache",
            MaxAge: TimeSpan.FromDays(1),
            SweepInterval: TimeSpan.FromHours(12),
            MaxBlobsPerSweep: 100,
            SweepJitterSeconds: 0);

        await service.CleanupExpiredCacheIfNeededAsync(settings, CancellationToken.None);

        Assert.Equal("cache/", containerClient.RequestedPrefix);
        Assert.Equal("cache/.af-cache-retention.lock", leaseCoordinator.RequestedLeaseBlobName);
        Assert.Equal(
            ["cache/expired-deleted.jpg", "cache/expired-after-failure.jpg"],
            containerClient.DeletedBlobNames);
        Assert.DoesNotContain("cache/.af-cache-retention.lock", containerClient.DeletedBlobNames);
        Assert.True(leaseCoordinator.LeaseHandle.IsDisposed);
    }

    /// <summary>
    /// Verifies that the configured scan limit bounds work performed by one sweep.
    /// </summary>
    [Fact]
    public async Task CleanupExpiredCacheIfNeededAsync_MaximumReached_StopsEnumeration()
    {
        DateTimeOffset expired = DateTimeOffset.UtcNow.AddDays(-10);
        RecordingBlobContainerClient containerClient = new(
        [
            CreateBlob("cache/first.jpg", expired),
            CreateBlob("cache/second.jpg", expired),
            CreateBlob("cache/third.jpg", expired)
        ]);
        AzureBlobCacheRetentionCleanupHostedService service = CreateService(
            containerClient,
            new RecordingLeaseCoordinator());
        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = new(
            Enabled: true,
            ContainerName: "cache-container",
            ContainerRootPath: "cache",
            MaxAge: TimeSpan.FromDays(1),
            SweepInterval: TimeSpan.FromHours(12),
            MaxBlobsPerSweep: 2,
            SweepJitterSeconds: 0);

        await service.CleanupExpiredCacheIfNeededAsync(settings, CancellationToken.None);

        Assert.Equal(["cache/first.jpg", "cache/second.jpg"], containerClient.DeletedBlobNames);
    }

    /// <summary>
    /// Verifies that an instance does no storage enumeration when another instance owns the distributed lease.
    /// </summary>
    [Fact]
    public async Task CleanupExpiredCacheIfNeededAsync_LeaseUnavailable_SkipsSweep()
    {
        RecordingBlobContainerClient containerClient = new(
        [
            CreateBlob("cache/expired.jpg", DateTimeOffset.UtcNow.AddDays(-10))
        ]);
        AzureBlobCacheRetentionCleanupHostedService service = CreateService(
            containerClient,
            new RecordingLeaseCoordinator { LeaseAvailable = false });
        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = new(
            Enabled: true,
            ContainerName: "cache-container",
            ContainerRootPath: "cache",
            MaxAge: TimeSpan.FromDays(1),
            SweepInterval: TimeSpan.FromHours(12),
            MaxBlobsPerSweep: 100,
            SweepJitterSeconds: 0);

        await service.CleanupExpiredCacheIfNeededAsync(settings, CancellationToken.None);

        Assert.Equal(0, containerClient.GetBlobsCallCount);
        Assert.Empty(containerClient.DeletedBlobNames);
    }

    /// <summary>
    /// Verifies that cancellation is propagated instead of being converted into a retry.
    /// </summary>
    [Fact]
    public async Task CleanupExpiredCacheIfNeededAsync_Cancelled_PropagatesCancellation()
    {
        RecordingBlobContainerClient containerClient = new([]);
        AzureBlobCacheRetentionCleanupHostedService service = CreateService(
            containerClient,
            new RecordingLeaseCoordinator());
        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = new(
            Enabled: true,
            ContainerName: "cache-container",
            ContainerRootPath: "cache",
            MaxAge: TimeSpan.FromDays(1),
            SweepInterval: TimeSpan.FromHours(12),
            MaxBlobsPerSweep: 100,
            SweepJitterSeconds: 0);
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.CleanupExpiredCacheIfNeededAsync(settings, cancellation.Token));
    }

    /// <summary>
    /// Verifies that losing the distributed lease cancels an active deletion without stopping the host.
    /// </summary>
    [Fact]
    public async Task CleanupExpiredCacheIfNeededAsync_LeaseLost_StopsActiveSweep()
    {
        RecordingBlobContainerClient containerClient = new(
        [
            CreateBlob("cache/expired.jpg", DateTimeOffset.UtcNow.AddDays(-10))
        ])
        {
            PauseDeletionUntilCancelled = true
        };
        RecordingLeaseCoordinator leaseCoordinator = new();
        AzureBlobCacheRetentionCleanupHostedService service = CreateService(containerClient, leaseCoordinator);
        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = new(
            Enabled: true,
            ContainerName: "cache-container",
            ContainerRootPath: "cache",
            MaxAge: TimeSpan.FromDays(1),
            SweepInterval: TimeSpan.FromHours(12),
            MaxBlobsPerSweep: 100,
            SweepJitterSeconds: 0);

        Task cleanup = service.CleanupExpiredCacheIfNeededAsync(settings, CancellationToken.None);
        await containerClient.DeletionStarted.WaitAsync(TimeSpan.FromSeconds(5));

        await leaseCoordinator.LeaseHandle.SignalLeaseLostAsync();
        await cleanup.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(containerClient.DeletedBlobNames);
        Assert.True(leaseCoordinator.LeaseHandle.IsDisposed);
    }

    private static AzureBlobCacheRetentionCleanupHostedService CreateService(
        RecordingBlobContainerClient containerClient,
        IAzureBlobRetentionLeaseCoordinator leaseCoordinator,
        IReadOnlyDictionary<string, string?>? settings = null)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
        AzureBlobFileSystemOptions options = new()
        {
            ConnectionString = "https://account.blob.core.windows.net",
            ContainerName = "cache-container",
            ContainerRootPath = "cache",
            VirtualPath = "~/media"
        };
        options.TryCreateBlobContainerClientUsingUri(_ => containerClient);

        return new AzureBlobCacheRetentionCleanupHostedService(
            configuration,
            new SingleNamedOptionsMonitor<AzureBlobFileSystemOptions>("ImageSharp", options),
            leaseCoordinator,
            NullLogger<AzureBlobCacheRetentionCleanupHostedService>.Instance);
    }

    private static BlobItem CreateBlob(string name, DateTimeOffset lastModified) =>
        BlobsModelFactory.BlobItem(
            name: name,
            properties: BlobsModelFactory.BlobItemProperties(
                accessTierInferred: false,
                lastModified: lastModified));

    private sealed class RecordingBlobContainerClient(IReadOnlyList<BlobItem> blobs) : BlobContainerClient
    {
        private readonly TaskCompletionSource _deletionStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public HashSet<string> FailingBlobNames { get; } = new(StringComparer.Ordinal);

        public List<string> DeletedBlobNames { get; } = [];

        public int GetBlobsCallCount { get; private set; }

        public bool PauseDeletionUntilCancelled { get; init; }

        public Task DeletionStarted => _deletionStarted.Task;

        public string? RequestedPrefix { get; private set; }

        public override AsyncPageable<BlobItem> GetBlobsAsync(
            BlobTraits traits = BlobTraits.None,
            BlobStates states = BlobStates.None,
            string? prefix = null,
            CancellationToken cancellationToken = default)
        {
            GetBlobsCallCount++;
            RequestedPrefix = prefix;
            Page<BlobItem> page = Page<BlobItem>.FromValues(blobs, continuationToken: null, new TestResponse(200));
            return AsyncPageable<BlobItem>.FromPages([page]);
        }

        public override async Task<Response<bool>> DeleteBlobIfExistsAsync(
            string blobName,
            DeleteSnapshotsOption snapshotsOption = DeleteSnapshotsOption.None,
            BlobRequestConditions? conditions = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _deletionStarted.TrySetResult();
            if (PauseDeletionUntilCancelled)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            if (FailingBlobNames.Contains(blobName))
            {
                throw new RequestFailedException(403, "Forbidden", "AuthorizationPermissionMismatch", null);
            }

            DeletedBlobNames.Add(blobName);
            return Response.FromValue(true, new TestResponse(202));
        }
    }

    private sealed class RecordingLeaseCoordinator : IAzureBlobRetentionLeaseCoordinator
    {
        public bool LeaseAvailable { get; init; } = true;

        public RecordingRetentionLease LeaseHandle { get; } = new();

        public string? RequestedLeaseBlobName { get; private set; }

        public Task<IAzureBlobRetentionLease?> TryAcquireAsync(
            BlobContainerClient containerClient,
            string leaseBlobName,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedLeaseBlobName = leaseBlobName;
            return Task.FromResult<IAzureBlobRetentionLease?>(LeaseAvailable ? LeaseHandle : null);
        }
    }

    private sealed class RecordingRetentionLease : IAzureBlobRetentionLease
    {
        private readonly CancellationTokenSource _leaseLostCancellation = new();

        public bool IsDisposed { get; private set; }

        public CancellationToken LeaseLostToken => _leaseLostCancellation.Token;

        public Task SignalLeaseLostAsync() => _leaseLostCancellation.CancelAsync();

        public ValueTask DisposeAsync()
        {
            IsDisposed = true;
            _leaseLostCancellation.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SingleNamedOptionsMonitor<TOptions>(string name, TOptions options)
        : IOptionsMonitor<TOptions>
    {
        public TOptions CurrentValue => options;

        public TOptions Get(string? requestedName) => string.Equals(requestedName, name, StringComparison.Ordinal)
            ? options
            : throw new InvalidOperationException($"No options are registered with name '{requestedName}'.");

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

        protected override bool TryGetHeader(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value)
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

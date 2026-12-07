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

    /// <summary>
    /// Verifies that bounded sweeps resume from the stored cursor, so blobs beyond the scan limit are eventually examined.
    /// </summary>
    [Fact]
    public async Task CleanupExpiredCacheIfNeededAsync_MoreBlobsThanLimit_ResumesFromStoredCursorUntilListingEnds()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        RecordingBlobContainerClient containerClient = new(
        [
            CreateBlob("cache/a-fresh.jpg", now.AddMinutes(-5)),
            CreateBlob("cache/b-fresh.jpg", now.AddMinutes(-5)),
            CreateBlob("cache/c-expired.jpg", now.AddDays(-10)),
            CreateBlob("cache/d-expired.jpg", now.AddDays(-10)),
            CreateBlob("cache/e-expired.jpg", now.AddDays(-10))
        ]);
        RecordingLeaseCoordinator leaseCoordinator = new();
        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = new(
            Enabled: true,
            ContainerName: "cache-container",
            ContainerRootPath: "cache",
            MaxAge: TimeSpan.FromDays(1),
            SweepInterval: TimeSpan.FromHours(12),
            MaxBlobsPerSweep: 2,
            SweepJitterSeconds: 0);

        // Each sweep runs on a new service instance, as it would on another node that acquires the shared lease.
        await CreateService(containerClient, leaseCoordinator).CleanupExpiredCacheIfNeededAsync(settings, CancellationToken.None);
        Assert.Empty(containerClient.DeletedBlobNames);
        Assert.Equal("cache/c-expired.jpg", leaseCoordinator.LeaseHandle.StoredCursor);

        await CreateService(containerClient, leaseCoordinator).CleanupExpiredCacheIfNeededAsync(settings, CancellationToken.None);
        Assert.Equal(["cache/c-expired.jpg", "cache/d-expired.jpg"], containerClient.DeletedBlobNames);
        Assert.Equal("cache/e-expired.jpg", leaseCoordinator.LeaseHandle.StoredCursor);

        await CreateService(containerClient, leaseCoordinator).CleanupExpiredCacheIfNeededAsync(settings, CancellationToken.None);
        Assert.Equal(
            ["cache/c-expired.jpg", "cache/d-expired.jpg", "cache/e-expired.jpg"],
            containerClient.DeletedBlobNames);
        Assert.Null(leaseCoordinator.LeaseHandle.StoredCursor);
        Assert.Equal([null, "cache/c-expired.jpg", "cache/e-expired.jpg"], containerClient.RequestedContinuationTokens);
    }

    /// <summary>
    /// Verifies that one sweep reads several pages when the scan limit allows it and clears the cursor at the end.
    /// </summary>
    [Fact]
    public async Task CleanupExpiredCacheIfNeededAsync_ListingEndsWithinLimit_ClearsCursorAndDoesNotRewriteUnchangedCursor()
    {
        DateTimeOffset expired = DateTimeOffset.UtcNow.AddDays(-10);
        RecordingBlobContainerClient containerClient = new(
        [
            CreateBlob("cache/first.jpg", expired),
            CreateBlob("cache/second.jpg", expired)
        ]);
        RecordingLeaseCoordinator leaseCoordinator = new();
        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = new(
            Enabled: true,
            ContainerName: "cache-container",
            ContainerRootPath: "cache",
            MaxAge: TimeSpan.FromDays(1),
            SweepInterval: TimeSpan.FromHours(12),
            MaxBlobsPerSweep: 100,
            SweepJitterSeconds: 0);

        await CreateService(containerClient, leaseCoordinator).CleanupExpiredCacheIfNeededAsync(settings, CancellationToken.None);

        Assert.Equal(["cache/first.jpg", "cache/second.jpg"], containerClient.DeletedBlobNames);
        Assert.Null(leaseCoordinator.LeaseHandle.StoredCursor);
        Assert.Equal(0, leaseCoordinator.LeaseHandle.CursorWriteCount);
    }

    /// <summary>
    /// Verifies that a cursor rejected by the service restarts the listing instead of failing every future sweep.
    /// </summary>
    [Fact]
    public async Task CleanupExpiredCacheIfNeededAsync_StoredCursorRejected_RestartsFromBeginning()
    {
        RecordingBlobContainerClient containerClient = new(
        [
            CreateBlob("cache/expired.jpg", DateTimeOffset.UtcNow.AddDays(-10))
        ])
        {
            RejectedContinuationToken = "stale-cursor"
        };
        RecordingLeaseCoordinator leaseCoordinator = new();
        leaseCoordinator.LeaseHandle.StoredCursor = "stale-cursor";
        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = new(
            Enabled: true,
            ContainerName: "cache-container",
            ContainerRootPath: "cache",
            MaxAge: TimeSpan.FromDays(1),
            SweepInterval: TimeSpan.FromHours(12),
            MaxBlobsPerSweep: 100,
            SweepJitterSeconds: 0);

        await CreateService(containerClient, leaseCoordinator).CleanupExpiredCacheIfNeededAsync(settings, CancellationToken.None);

        Assert.Equal(["stale-cursor", null], containerClient.RequestedContinuationTokens);
        Assert.Equal(["cache/expired.jpg"], containerClient.DeletedBlobNames);
        Assert.Null(leaseCoordinator.LeaseHandle.StoredCursor);
    }

    /// <summary>
    /// Verifies that every scheduling and lease interval keeps its documented default when not configured.
    /// </summary>
    [Fact]
    public void ResolveSettings_IntervalsNotConfigured_UsesDefaults()
    {
        AzureBlobCacheRetentionCleanupHostedService service = CreateService(
            new RecordingBlobContainerClient([]),
            new RecordingLeaseCoordinator(),
            new Dictionary<string, string?>
            {
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:Enabled"] = "true"
            });

        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = service.ResolveSettings();

        Assert.Equal(TimeSpan.FromHours(12), settings.SweepInterval);
        Assert.Equal(TimeSpan.FromMinutes(5), settings.BacklogSweepDelay);
        Assert.Equal(TimeSpan.FromMinutes(5), settings.DisabledCheckInterval);
        Assert.Equal(TimeSpan.FromMinutes(1), settings.ScheduleCheckInterval);
        Assert.Equal(TimeSpan.FromMinutes(1), settings.RetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(60), settings.LeaseTiming.Duration);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.LeaseTiming.RenewalInterval);
    }

    /// <summary>
    /// Verifies that configured intervals are applied in normal mode.
    /// </summary>
    [Fact]
    public void ResolveSettings_IntervalsConfigured_AppliesValues()
    {
        AzureBlobCacheRetentionCleanupHostedService service = CreateService(
            new RecordingBlobContainerClient([]),
            new RecordingLeaseCoordinator(),
            new Dictionary<string, string?>
            {
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:Enabled"] = "true",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:SweepIntervalHours"] = "6",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:BacklogSweepDelaySeconds"] = "120",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:DisabledCheckIntervalSeconds"] = "900",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:ScheduleCheckIntervalSeconds"] = "30",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:RetryDelaySeconds"] = "240",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:LeaseDurationSeconds"] = "45",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:LeaseRenewalIntervalSeconds"] = "15"
            });

        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = service.ResolveSettings();

        Assert.Equal(TimeSpan.FromHours(6), settings.SweepInterval);
        Assert.Equal(TimeSpan.FromSeconds(120), settings.BacklogSweepDelay);
        Assert.Equal(TimeSpan.FromSeconds(900), settings.DisabledCheckInterval);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.ScheduleCheckInterval);
        Assert.Equal(TimeSpan.FromSeconds(240), settings.RetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(45), settings.LeaseTiming.Duration);
        Assert.Equal(TimeSpan.FromSeconds(15), settings.LeaseTiming.RenewalInterval);
    }

    /// <summary>
    /// Verifies that the shared intervals also apply in test mode, where the sweep interval comes from test-mode settings.
    /// </summary>
    [Fact]
    public void ResolveSettings_TestMode_AppliesSharedIntervals()
    {
        AzureBlobCacheRetentionCleanupHostedService service = CreateService(
            new RecordingBlobContainerClient([]),
            new RecordingLeaseCoordinator(),
            new Dictionary<string, string?>
            {
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:TestModeEnable"] = "true",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:SweepIntervalHours"] = "6",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:RetryDelaySeconds"] = "10",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:LeaseDurationSeconds"] = "20"
            });

        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = service.ResolveSettings();

        Assert.Equal(TimeSpan.FromSeconds(30), settings.SweepInterval);
        Assert.Equal(TimeSpan.FromSeconds(10), settings.RetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(20), settings.LeaseTiming.Duration);
        Assert.Equal(TimeSpan.FromSeconds(15), settings.LeaseTiming.RenewalInterval);
    }

    /// <summary>
    /// Verifies that intervals are clamped, including Azure lease limits and a renewal shorter than the lease.
    /// </summary>
    [Fact]
    public void ResolveSettings_IntervalsOutOfRange_ClampsValues()
    {
        AzureBlobCacheRetentionCleanupHostedService service = CreateService(
            new RecordingBlobContainerClient([]),
            new RecordingLeaseCoordinator(),
            new Dictionary<string, string?>
            {
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:Enabled"] = "true",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:SweepIntervalHours"] = "0",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:BacklogSweepDelaySeconds"] = "1",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:DisabledCheckIntervalSeconds"] = int.MaxValue.ToString(),
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:ScheduleCheckIntervalSeconds"] = "-10",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:RetryDelaySeconds"] = "0",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:LeaseDurationSeconds"] = "5",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:LeaseRenewalIntervalSeconds"] = "60"
            });

        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = service.ResolveSettings();

        Assert.Equal(TimeSpan.FromHours(1), settings.SweepInterval);
        Assert.Equal(TimeSpan.FromSeconds(5), settings.BacklogSweepDelay);
        Assert.Equal(TimeSpan.FromDays(1), settings.DisabledCheckInterval);
        Assert.Equal(TimeSpan.FromSeconds(1), settings.ScheduleCheckInterval);
        Assert.Equal(TimeSpan.FromSeconds(5), settings.RetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(15), settings.LeaseTiming.Duration);
        Assert.Equal(TimeSpan.FromSeconds(10), settings.LeaseTiming.RenewalInterval);
    }

    /// <summary>
    /// Verifies that the configured lease timing reaches the distributed lease coordinator.
    /// </summary>
    [Fact]
    public async Task CleanupExpiredCacheIfNeededAsync_ConfiguredLeaseTiming_IsPassedToCoordinator()
    {
        RecordingLeaseCoordinator leaseCoordinator = new();
        AzureBlobRetentionLeaseTiming timing = new(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(8));
        AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = new(
            Enabled: true,
            ContainerName: "cache-container",
            ContainerRootPath: "cache",
            MaxAge: TimeSpan.FromDays(1),
            SweepInterval: TimeSpan.FromHours(12),
            MaxBlobsPerSweep: 100,
            SweepJitterSeconds: 0)
        {
            LeaseTiming = timing
        };

        await CreateService(new RecordingBlobContainerClient([]), leaseCoordinator)
            .CleanupExpiredCacheIfNeededAsync(settings, CancellationToken.None);

        Assert.Equal(timing, leaseCoordinator.RequestedTiming);
    }

    /// <summary>
    /// Verifies that a malformed retention value blocks startup with a clear failure instead of stopping the host later.
    /// </summary>
    [Fact]
    public async Task StartAsync_MalformedRetentionValue_BlocksStartup()
    {
        AzureBlobCacheRetentionCleanupHostedService service = CreateService(
            new RecordingBlobContainerClient([]),
            new RecordingLeaseCoordinator(),
            new Dictionary<string, string?>
            {
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:Enabled"] = "true",
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:NumberOfDays"] = "ninety"
            });

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StartAsync(CancellationToken.None));

        Assert.Contains("NumberOfDays", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies that a malformed value reloaded at runtime pauses cleanup instead of throwing.
    /// </summary>
    [Fact]
    public void TryResolveSettings_MalformedRetentionValue_ReturnsFalseWithoutThrowing()
    {
        AzureBlobCacheRetentionCleanupHostedService service = CreateService(
            new RecordingBlobContainerClient([]),
            new RecordingLeaseCoordinator(),
            new Dictionary<string, string?>
            {
                ["Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention:MaxBlobsPerSweep"] = "many"
            });

        bool resolved = service.TryResolveSettings(out AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings? settings);

        Assert.False(resolved);
        Assert.Null(settings);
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
            return new NameMarkerPageable(this);
        }

        /// <summary>
        /// Gets the continuation tokens requested by each listing call, in order.
        /// </summary>
        public List<string?> RequestedContinuationTokens { get; } = [];

        /// <summary>
        /// Gets or sets a continuation token that the fake service rejects with a 400 response.
        /// </summary>
        public string? RejectedContinuationToken { get; init; }

        private IEnumerable<Page<BlobItem>> ReadPages(string? continuationToken, int? pageSizeHint)
        {
            RequestedContinuationTokens.Add(continuationToken);
            if (continuationToken is not null &&
                string.Equals(continuationToken, RejectedContinuationToken, StringComparison.Ordinal))
            {
                throw new RequestFailedException(400, "The continuation token is invalid.", "OutOfRangeInput", null);
            }

            // Real markers are name-based, so deletions made while listing never shift the next page.
            int startIndex = continuationToken is null
                ? 0
                : blobs.TakeWhile(blob => string.CompareOrdinal(blob.Name, continuationToken) < 0).Count();
            int pageSize = pageSizeHint ?? int.MaxValue;
            while (startIndex < blobs.Count)
            {
                BlobItem[] values = blobs.Skip(startIndex).Take(pageSize).ToArray();
                startIndex += values.Length;
                string? nextToken = startIndex < blobs.Count ? blobs[startIndex].Name : null;
                yield return Page<BlobItem>.FromValues(values, nextToken, new TestResponse(200));
            }

            if (blobs.Count == 0)
            {
                yield return Page<BlobItem>.FromValues([], continuationToken: null, new TestResponse(200));
            }
        }

        private sealed class NameMarkerPageable(RecordingBlobContainerClient owner) : AsyncPageable<BlobItem>
        {
            public override async IAsyncEnumerable<Page<BlobItem>> AsPages(
                string? continuationToken = null,
                int? pageSizeHint = null)
            {
                foreach (Page<BlobItem> page in owner.ReadPages(continuationToken, pageSizeHint))
                {
                    await Task.Yield();
                    yield return page;
                }
            }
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

        public AzureBlobRetentionLeaseTiming? RequestedTiming { get; private set; }

        public Task<IAzureBlobRetentionLease?> TryAcquireAsync(
            BlobContainerClient containerClient,
            string leaseBlobName,
            CancellationToken cancellationToken,
            AzureBlobRetentionLeaseTiming? timing = null)
        {
            RequestedTiming = timing;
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

        public string? StoredCursor { get; set; }

        public int CursorWriteCount { get; private set; }

        public Task<string?> ReadSweepCursorAsync(CancellationToken cancellationToken) => Task.FromResult(StoredCursor);

        public Task WriteSweepCursorAsync(string? cursor, CancellationToken cancellationToken)
        {
            CursorWriteCount++;
            StoredCursor = cursor;
            return Task.CompletedTask;
        }

        public Task SignalLeaseLostAsync() => _leaseLostCancellation.CancelAsync();

        public ValueTask DisposeAsync()
        {
            IsDisposed = true;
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

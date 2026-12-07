using AF.Umbraco.Azure.Blob.Media.Storage.Bootstrap;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Specialized;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Umbraco.StorageProviders.AzureBlob.IO;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Tests;

/// <summary>
/// Verifies distributed retention lease behavior against Azurite.
/// </summary>
public sealed class AzureBlobRetentionLeaseAzuriteTests
{
    private const string ConnectionStringEnvironmentVariable = "AFUABMS_AZURITE_CONNECTION_STRING";
    private const string LeaseBlobName = "cache/.af-cache-retention.lock";

    /// <summary>
    /// Verifies that a competing coordinator skips acquisition without disrupting the active lease owner.
    /// </summary>
    [AzuriteFact]
    [Trait("Category", "Azurite")]
    public async Task ActiveLease_ContentionReturnsNullWithoutInterruptingOwner()
    {
        string connectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable)
            ?? throw new InvalidOperationException("Azurite connection string is required.");
        BlobContainerClient container = new(connectionString, $"afuabms-it-{Guid.NewGuid():N}");

        try
        {
            await container.CreateAsync();
            AzureBlobRetentionLeaseCoordinator firstCoordinator = new(
                NullLogger<AzureBlobRetentionLeaseCoordinator>.Instance);
            RecordingLogger<AzureBlobRetentionLeaseCoordinator> secondLogger = new();
            AzureBlobRetentionLeaseCoordinator secondCoordinator = new(secondLogger);
            await using IAzureBlobRetentionLease firstLease = await firstCoordinator.TryAcquireAsync(
                container,
                LeaseBlobName,
                CancellationToken.None)
                ?? throw new InvalidOperationException("The first retention lease was not acquired.");

            await using IAzureBlobRetentionLease? secondLease = await secondCoordinator.TryAcquireAsync(
                container,
                LeaseBlobName,
                CancellationToken.None);

            Assert.Null(secondLease);
            Assert.False(firstLease.LeaseLostToken.IsCancellationRequested);
            Assert.Empty(secondLogger.LogLevels);
        }
        finally
        {
            await container.DeleteIfExistsAsync();
        }
    }

    /// <summary>
    /// Verifies that a failed renewal signals lease loss before another coordinator starts work.
    /// </summary>
    [AzuriteFact]
    [Trait("Category", "Azurite")]
    public async Task ForcedLeaseLoss_CancelsOwnerAndAllowsReacquisition()
    {
        string connectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable)
            ?? throw new InvalidOperationException("Azurite connection string is required.");
        BlobContainerClient container = new(connectionString, $"afuabms-it-{Guid.NewGuid():N}");

        try
        {
            await container.CreateAsync();
            AzureBlobRetentionLeaseCoordinator firstCoordinator = new(
                NullLogger<AzureBlobRetentionLeaseCoordinator>.Instance);
            AzureBlobRetentionLeaseCoordinator secondCoordinator = new(
                NullLogger<AzureBlobRetentionLeaseCoordinator>.Instance);
            await using IAzureBlobRetentionLease firstLease = await firstCoordinator.TryAcquireAsync(
                container,
                LeaseBlobName,
                CancellationToken.None)
                ?? throw new InvalidOperationException("The first retention lease was not acquired.");

            BlobLeaseClient externalLeaseClient = container
                .GetBlobClient(LeaseBlobName)
                .GetBlobLeaseClient();
            await externalLeaseClient.BreakAsync(TimeSpan.Zero);

            Task leaseLost = Task.Delay(Timeout.InfiniteTimeSpan, firstLease.LeaseLostToken);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => leaseLost.WaitAsync(TimeSpan.FromSeconds(40)));
            Assert.True(firstLease.LeaseLostToken.IsCancellationRequested);

            await using IAzureBlobRetentionLease? secondLease = await secondCoordinator.TryAcquireAsync(
                container,
                LeaseBlobName,
                CancellationToken.None);
            Assert.NotNull(secondLease);
        }
        finally
        {
            await container.DeleteIfExistsAsync();
        }
    }

    /// <summary>
    /// Verifies that a short configured lease stays owned through renewal beyond its own duration.
    /// </summary>
    [AzuriteFact]
    [Trait("Category", "Azurite")]
    public async Task ShortConfiguredLease_IsRenewedBeyondItsDuration()
    {
        string connectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable)
            ?? throw new InvalidOperationException("Azurite connection string is required.");
        BlobContainerClient container = new(connectionString, $"afuabms-it-{Guid.NewGuid():N}");

        try
        {
            await container.CreateAsync();
            AzureBlobRetentionLeaseCoordinator firstCoordinator = new(
                NullLogger<AzureBlobRetentionLeaseCoordinator>.Instance);
            AzureBlobRetentionLeaseCoordinator secondCoordinator = new(
                NullLogger<AzureBlobRetentionLeaseCoordinator>.Instance);
            AzureBlobRetentionLeaseTiming timing = new(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(5));
            await using IAzureBlobRetentionLease firstLease = await firstCoordinator.TryAcquireAsync(
                container,
                LeaseBlobName,
                CancellationToken.None,
                timing)
                ?? throw new InvalidOperationException("The first retention lease was not acquired.");

            await Task.Delay(TimeSpan.FromSeconds(20));

            await using IAzureBlobRetentionLease? secondLease = await secondCoordinator.TryAcquireAsync(
                container,
                LeaseBlobName,
                CancellationToken.None,
                timing);
            Assert.Null(secondLease);
            Assert.False(firstLease.LeaseLostToken.IsCancellationRequested);
        }
        finally
        {
            await container.DeleteIfExistsAsync();
        }
    }

    /// <summary>
    /// Verifies that the sweep cursor is stored on the lease blob and survives lease release and reacquisition.
    /// </summary>
    [AzuriteFact]
    [Trait("Category", "Azurite")]
    public async Task SweepCursor_IsStoredUnderLeaseAndSurvivesReacquisition()
    {
        string connectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable)
            ?? throw new InvalidOperationException("Azurite connection string is required.");
        BlobContainerClient container = new(connectionString, $"afuabms-it-{Guid.NewGuid():N}");

        try
        {
            await container.CreateAsync();
            AzureBlobRetentionLeaseCoordinator coordinator = new(
                NullLogger<AzureBlobRetentionLeaseCoordinator>.Instance);

            await using (IAzureBlobRetentionLease firstLease = await coordinator.TryAcquireAsync(
                container,
                LeaseBlobName,
                CancellationToken.None)
                ?? throw new InvalidOperationException("The first retention lease was not acquired."))
            {
                Assert.Null(await firstLease.ReadSweepCursorAsync(CancellationToken.None));
                await firstLease.WriteSweepCursorAsync("2!76!marker/with+symbols==", CancellationToken.None);
            }

            await using IAzureBlobRetentionLease secondLease = await coordinator.TryAcquireAsync(
                container,
                LeaseBlobName,
                CancellationToken.None)
                ?? throw new InvalidOperationException("The second retention lease was not acquired.");

            Assert.Equal("2!76!marker/with+symbols==", await secondLease.ReadSweepCursorAsync(CancellationToken.None));
            await secondLease.WriteSweepCursorAsync(null, CancellationToken.None);
            Assert.Null(await secondLease.ReadSweepCursorAsync(CancellationToken.None));
        }
        finally
        {
            await container.DeleteIfExistsAsync();
        }
    }

    /// <summary>
    /// Verifies with real service markers that bounded sweeps resume until every expired blob has been examined.
    /// </summary>
    [AzuriteFact]
    [Trait("Category", "Azurite")]
    public async Task BoundedSweeps_ResumeWithServiceMarkersUntilCacheIsCovered()
    {
        string connectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable)
            ?? throw new InvalidOperationException("Azurite connection string is required.");
        string containerName = $"afuabms-it-{Guid.NewGuid():N}";
        BlobContainerClient container = new(connectionString, containerName);

        try
        {
            await container.CreateAsync();
            string[] cacheBlobNames = ["cache/a.jpg", "cache/b.jpg", "cache/c.jpg", "cache/d.jpg", "cache/e.jpg"];
            foreach (string blobName in cacheBlobNames)
            {
                await container.UploadBlobAsync(blobName, BinaryData.FromString(blobName));
            }

            await container.UploadBlobAsync("media/keep.jpg", BinaryData.FromString("media"));
            await Task.Delay(TimeSpan.FromSeconds(2));

            AzureBlobCacheRetentionCleanupHostedService.CacheRetentionRuntimeSettings settings = new(
                Enabled: true,
                ContainerName: containerName,
                ContainerRootPath: "cache",
                MaxAge: TimeSpan.FromSeconds(1),
                SweepInterval: TimeSpan.FromHours(12),
                MaxBlobsPerSweep: 2,
                SweepJitterSeconds: 0);
            AzureBlobRetentionLeaseCoordinator coordinator = new(
                NullLogger<AzureBlobRetentionLeaseCoordinator>.Instance);

            // The lease blob is part of the listing, so six entries need three sweeps of two.
            for (int sweep = 0; sweep < 3; sweep++)
            {
                AzureBlobCacheRetentionCleanupHostedService service = CreateRetentionService(
                    connectionString,
                    containerName,
                    coordinator);
                await service.CleanupExpiredCacheIfNeededAsync(settings, CancellationToken.None);
            }

            List<string> remainingBlobNames = [];
            await foreach (global::Azure.Storage.Blobs.Models.BlobItem blob in container.GetBlobsAsync())
            {
                remainingBlobNames.Add(blob.Name);
            }

            Assert.Equal([LeaseBlobName, "media/keep.jpg"], remainingBlobNames);

            await using IAzureBlobRetentionLease lease = await coordinator.TryAcquireAsync(
                container,
                LeaseBlobName,
                CancellationToken.None)
                ?? throw new InvalidOperationException("The retention lease was not acquired.");
            Assert.Null(await lease.ReadSweepCursorAsync(CancellationToken.None));
        }
        finally
        {
            await container.DeleteIfExistsAsync();
        }
    }

    private static AzureBlobCacheRetentionCleanupHostedService CreateRetentionService(
        string connectionString,
        string containerName,
        IAzureBlobRetentionLeaseCoordinator coordinator)
    {
        AzureBlobFileSystemOptions options = new()
        {
            ConnectionString = connectionString,
            ContainerName = containerName,
            ContainerRootPath = "cache",
            VirtualPath = "~/media"
        };

        return new AzureBlobCacheRetentionCleanupHostedService(
            new ConfigurationBuilder().Build(),
            new StaticOptionsMonitor(options),
            coordinator,
            NullLogger<AzureBlobCacheRetentionCleanupHostedService>.Instance);
    }

    private sealed class StaticOptionsMonitor(AzureBlobFileSystemOptions options)
        : IOptionsMonitor<AzureBlobFileSystemOptions>
    {
        /// <inheritdoc/>
        public AzureBlobFileSystemOptions CurrentValue => options;

        /// <inheritdoc/>
        public AzureBlobFileSystemOptions Get(string? name) => options;

        /// <inheritdoc/>
        public IDisposable? OnChange(Action<AzureBlobFileSystemOptions, string?> listener) => null;
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        /// <summary>
        /// Gets the levels emitted during the test operation.
        /// </summary>
        public List<LogLevel> LogLevels { get; } = [];

        /// <inheritdoc/>
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => NullScope.Instance;

        /// <inheritdoc/>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc/>
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => LogLevels.Add(logLevel);
    }

    private sealed class NullScope : IDisposable
    {
        /// <summary>
        /// Gets the reusable no-op scope.
        /// </summary>
        public static NullScope Instance { get; } = new();

        /// <inheritdoc/>
        public void Dispose()
        {
        }
    }
}

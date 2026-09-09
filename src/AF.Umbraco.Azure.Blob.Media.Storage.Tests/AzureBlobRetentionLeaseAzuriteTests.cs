using AF.Umbraco.Azure.Blob.Media.Storage.Bootstrap;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Specialized;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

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
            Assert.Contains(LogLevel.Debug, secondLogger.LogLevels);
            Assert.DoesNotContain(secondLogger.LogLevels, level => level >= LogLevel.Warning);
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

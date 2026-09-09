using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AF.Umbraco.Azure.Blob.Media.Storage.Configuration;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Umbraco.StorageProviders.AzureBlob.IO;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Bootstrap;

/// <summary>
/// Periodically removes expired ImageSharp cache blobs based on configurable retention settings.
/// </summary>
/// <param name="configuration">The application configuration containing cache-retention settings.</param>
/// <param name="azureBlobOptions">The named Azure Blob options used by the ImageSharp filesystem.</param>
/// <param name="leaseCoordinator">The distributed lease coordinator that prevents concurrent sweeps.</param>
/// <param name="logger">The structured logger for cleanup diagnostics.</param>
internal sealed class AzureBlobCacheRetentionCleanupHostedService(
    IConfiguration configuration,
    IOptionsMonitor<AzureBlobFileSystemOptions> azureBlobOptions,
    IAzureBlobRetentionLeaseCoordinator leaseCoordinator,
    ILogger<AzureBlobCacheRetentionCleanupHostedService> logger) : BackgroundService
{
    private const string LogPrefix = "[AFUABMS]";
    private const string ImageSharpSectionPath = "Umbraco:Storage:AzureBlob:ImageSharp";
    private const string ImageSharpFileSystemName = "ImageSharp";
    private const string LeaseBlobFileName = ".af-cache-retention.lock";
    private const int DefaultMaxBlobsPerSweep = 10_000;
    private const int MaximumAllowedBlobsPerSweep = 1_000_000;
    internal const int MaximumRetentionDays = 36_500;
    private const int DefaultSweepJitterSeconds = 300;
    private const int MaximumSweepJitterSeconds = 3_600;
    private static readonly TimeSpan DefaultDisabledPoll = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RetryOnError = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _retentionSweepLock = new(1, 1);
    private DateTimeOffset _nextRetentionSweepUtc = DateTimeOffset.MinValue;

    /// <summary>
    /// Runs the background cleanup loop until application shutdown.
    /// </summary>
    /// <param name="stoppingToken">Cancellation token.</param>
    /// <returns>A task that completes when the host is stopping.</returns>
    /// <exception cref="OperationCanceledException">The host requests cancellation while the service is waiting or sweeping.</exception>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            CacheRetentionRuntimeSettings settings = ResolveSettings();
            if (!settings.Enabled)
            {
                await Task.Delay(DefaultDisabledPoll, stoppingToken).ConfigureAwait(false);
                continue;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (now < _nextRetentionSweepUtc)
            {
                TimeSpan wait = _nextRetentionSweepUtc - now;
                if (wait > TimeSpan.FromMinutes(1))
                {
                    wait = TimeSpan.FromMinutes(1);
                }

                await Task.Delay(wait, stoppingToken).ConfigureAwait(false);
                continue;
            }

            await CleanupExpiredCacheIfNeededAsync(settings, stoppingToken).ConfigureAwait(false);
        }
    }

    internal CacheRetentionRuntimeSettings ResolveSettings()
    {
        IConfigurationSection imageSharpSection = configuration.GetSection(ImageSharpSectionPath);
        IConfigurationSection retentionSection = imageSharpSection.GetSection("CacheRetention");

        AzureBlobFileSystemOptions storageOptions = azureBlobOptions.Get(ImageSharpFileSystemName);
        string containerName = storageOptions.ContainerName ?? string.Empty;
        string containerRootPath = AzureBlobCachePath.Resolve(storageOptions.ContainerRootPath);
        int maxBlobsPerSweep = Math.Clamp(
            retentionSection.GetValue<int?>("MaxBlobsPerSweep") ?? DefaultMaxBlobsPerSweep,
            1,
            MaximumAllowedBlobsPerSweep);
        int sweepJitterSeconds = Math.Clamp(
            retentionSection.GetValue<int?>("SweepJitterSeconds") ?? DefaultSweepJitterSeconds,
            0,
            MaximumSweepJitterSeconds);

        bool testModeEnable = retentionSection.GetValue<bool?>("TestModeEnable") ?? false;
        if (testModeEnable)
        {
            int testModeSweepSeconds = retentionSection.GetValue<int?>("TestModeSweepSeconds") ?? 30;
            int testModeMaxAgeMinutes = retentionSection.GetValue<int?>("TestModeMaxAgeMinutes") ?? 10;

            return new CacheRetentionRuntimeSettings(
                Enabled: true,
                ContainerName: containerName,
                ContainerRootPath: containerRootPath,
                MaxAge: TimeSpan.FromMinutes(Math.Max(1, testModeMaxAgeMinutes)),
                SweepInterval: TimeSpan.FromSeconds(Math.Max(5, testModeSweepSeconds)),
                MaxBlobsPerSweep: maxBlobsPerSweep,
                SweepJitterSeconds: sweepJitterSeconds);
        }

        bool enabled = retentionSection.GetValue<bool?>("Enabled") ?? false;
        int numberOfDays = Math.Clamp(
            retentionSection.GetValue<int?>("NumberOfDays") ?? 90,
            1,
            MaximumRetentionDays);

        return new CacheRetentionRuntimeSettings(
            Enabled: enabled,
            ContainerName: containerName,
            ContainerRootPath: containerRootPath,
            MaxAge: TimeSpan.FromDays(numberOfDays),
            SweepInterval: TimeSpan.FromHours(12),
            MaxBlobsPerSweep: maxBlobsPerSweep,
            SweepJitterSeconds: sweepJitterSeconds);
    }

    internal async Task CleanupExpiredCacheIfNeededAsync(
        CacheRetentionRuntimeSettings settings,
        CancellationToken cancellationToken)
    {
        if (!await _retentionSweepLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (now < _nextRetentionSweepUtc)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(settings.ContainerName))
            {
                logger.LogWarning(
                    "{LogPrefix} Cache retention cleanup skipped because ImageSharp storage settings are incomplete.",
                    LogPrefix);
                _nextRetentionSweepUtc = DateTimeOffset.UtcNow.Add(RetryOnError);
                return;
            }

            BlobContainerClient containerClient = azureBlobOptions
                .Get(ImageSharpFileSystemName)
                .CreateBlobContainerClient();
            string cachePrefix = AzureBlobCachePath.ToListingPrefix(settings.ContainerRootPath);
            string leaseBlobName = $"{cachePrefix}{LeaseBlobFileName}";

            await using IAzureBlobRetentionLease? retentionLease = await leaseCoordinator
                .TryAcquireAsync(containerClient, leaseBlobName, cancellationToken)
                .ConfigureAwait(false);
            if (retentionLease is null)
            {
                _nextRetentionSweepUtc = CalculateNextSweep(DateTimeOffset.UtcNow, RetryOnError, settings.SweepJitterSeconds);
                return;
            }

            using CancellationTokenSource sweepCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                retentionLease.LeaseLostToken);
            try
            {
                await SweepExpiredBlobsAsync(
                    containerClient,
                    settings,
                    cachePrefix,
                    leaseBlobName,
                    sweepCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (
                retentionLease.LeaseLostToken.IsCancellationRequested &&
                !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(
                    "{LogPrefix} Azure Blob cache retention sweep stopped because the distributed lease was lost.",
                    LogPrefix);
                _nextRetentionSweepUtc = DateTimeOffset.UtcNow.Add(RetryOnError);
                return;
            }

            _nextRetentionSweepUtc = CalculateNextSweep(
                DateTimeOffset.UtcNow,
                settings.SweepInterval,
                settings.SweepJitterSeconds);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "{LogPrefix} Unable to apply Azure Blob cache retention cleanup.",
                LogPrefix);

            _nextRetentionSweepUtc = DateTimeOffset.UtcNow.Add(RetryOnError);
        }
        finally
        {
            _retentionSweepLock.Release();
        }
    }

    private async Task SweepExpiredBlobsAsync(
        BlobContainerClient containerClient,
        CacheRetentionRuntimeSettings settings,
        string cachePrefix,
        string leaseBlobName,
        CancellationToken cancellationToken)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        DateTimeOffset cutoff = DateTimeOffset.UtcNow.Subtract(settings.MaxAge);
        int scannedCount = 0;
        int deletedCount = 0;
        int failedCount = 0;
        bool scanLimitReached = false;

        await foreach (BlobItem blob in containerClient.GetBlobsAsync(prefix: cachePrefix, cancellationToken: cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (scannedCount >= settings.MaxBlobsPerSweep)
            {
                scanLimitReached = true;
                break;
            }

            scannedCount++;
            if (string.Equals(blob.Name, leaseBlobName, StringComparison.Ordinal))
            {
                continue;
            }

            DateTimeOffset? lastModified = blob.Properties.LastModified;
            if (!lastModified.HasValue || lastModified.Value >= cutoff)
            {
                continue;
            }

            try
            {
                Response<bool> result = await containerClient
                    .DeleteBlobIfExistsAsync(blob.Name, DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                if (result.Value)
                {
                    deletedCount++;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (RequestFailedException ex)
            {
                failedCount++;
                logger.LogWarning(
                    ex,
                    "{LogPrefix} Unable to delete expired ImageSharp cache blob '{BlobName}'.",
                    LogPrefix,
                    blob.Name);
            }
        }

        stopwatch.Stop();
        logger.LogInformation(
            "{LogPrefix} Azure Blob cache retention sweep completed. Container={ContainerName}; Prefix={CachePrefix}; Scanned={ScannedCount}; Deleted={DeletedCount}; Failed={FailedCount}; LimitReached={ScanLimitReached}; DurationMs={DurationMilliseconds}; MaxAge={MaxAge}.",
            LogPrefix,
            settings.ContainerName,
            cachePrefix,
            scannedCount,
            deletedCount,
            failedCount,
            scanLimitReached,
            stopwatch.ElapsedMilliseconds,
            settings.MaxAge);
    }

    private static DateTimeOffset CalculateNextSweep(
        DateTimeOffset now,
        TimeSpan interval,
        int maximumJitterSeconds)
    {
        int jitterSeconds = maximumJitterSeconds == 0
            ? 0
            : Random.Shared.Next(0, maximumJitterSeconds + 1);
        return now.Add(interval).AddSeconds(jitterSeconds);
    }

    internal sealed record CacheRetentionRuntimeSettings(
        bool Enabled,
        string ContainerName,
        string ContainerRootPath,
        TimeSpan MaxAge,
        TimeSpan SweepInterval,
        int MaxBlobsPerSweep,
        int SweepJitterSeconds);
}

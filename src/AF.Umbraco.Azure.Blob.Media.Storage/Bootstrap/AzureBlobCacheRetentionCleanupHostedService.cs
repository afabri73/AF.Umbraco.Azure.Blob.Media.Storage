using System;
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
/// <param name="logger">The structured logger for cleanup diagnostics.</param>
internal sealed class AzureBlobCacheRetentionCleanupHostedService(
    IConfiguration configuration,
    IOptionsMonitor<AzureBlobFileSystemOptions> azureBlobOptions,
    ILogger<AzureBlobCacheRetentionCleanupHostedService> logger) : BackgroundService
{
    private const string LogPrefix = "[AFUABMS]";
    private const string ImageSharpSectionPath = "Umbraco:Storage:AzureBlob:ImageSharp";
    private const string ImageSharpFileSystemName = "ImageSharp";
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

    private CacheRetentionRuntimeSettings ResolveSettings()
    {
        IConfigurationSection imageSharpSection = configuration.GetSection(ImageSharpSectionPath);
        IConfigurationSection retentionSection = imageSharpSection.GetSection("CacheRetention");

        AzureBlobFileSystemOptions storageOptions = azureBlobOptions.Get(ImageSharpFileSystemName);
        string containerName = storageOptions.ContainerName ?? string.Empty;
        string containerRootPath = AzureBlobCachePath.Resolve(storageOptions.ContainerRootPath);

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
                SweepInterval: TimeSpan.FromSeconds(Math.Max(5, testModeSweepSeconds)));
        }

        bool enabled = retentionSection.GetValue<bool?>("Enabled") ?? false;
        int numberOfDays = retentionSection.GetValue<int?>("NumberOfDays") ?? 90;

        return new CacheRetentionRuntimeSettings(
            Enabled: enabled,
            ContainerName: containerName,
            ContainerRootPath: containerRootPath,
            MaxAge: TimeSpan.FromDays(Math.Max(1, numberOfDays)),
            SweepInterval: TimeSpan.FromHours(12));
    }

    private async Task CleanupExpiredCacheIfNeededAsync(CacheRetentionRuntimeSettings settings, CancellationToken cancellationToken)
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
            DateTimeOffset cutoff = DateTimeOffset.UtcNow.Subtract(settings.MaxAge);
            string cachePrefix = AzureBlobCachePath.ToListingPrefix(settings.ContainerRootPath);

            int deletedCount = 0;
            await foreach (BlobItem blob in containerClient.GetBlobsAsync(prefix: cachePrefix, cancellationToken: cancellationToken))
            {
                DateTimeOffset? lastModified = blob.Properties.LastModified;
                if (!lastModified.HasValue || lastModified.Value >= cutoff)
                {
                    continue;
                }

                Response<bool> result = await containerClient
                    .DeleteBlobIfExistsAsync(blob.Name, DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                if (result.Value)
                {
                    deletedCount++;
                }
            }

            logger.LogInformation(
                "{LogPrefix} Azure Blob cache retention sweep completed. Container={ContainerName}; Deleted={DeletedCount}; MaxAge={MaxAge}.",
                LogPrefix,
                settings.ContainerName,
                deletedCount,
                settings.MaxAge);

            _nextRetentionSweepUtc = DateTimeOffset.UtcNow.Add(settings.SweepInterval);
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

    private sealed record CacheRetentionRuntimeSettings(
        bool Enabled,
        string ContainerName,
        string ContainerRootPath,
        TimeSpan MaxAge,
        TimeSpan SweepInterval);
}

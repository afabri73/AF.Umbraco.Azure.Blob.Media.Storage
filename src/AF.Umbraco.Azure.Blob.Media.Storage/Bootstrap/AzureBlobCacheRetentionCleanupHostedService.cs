using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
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
    private const int DefaultSweepIntervalHours = 12;
    private const int MaximumSweepIntervalHours = 8_760;
    private const int DefaultBacklogSweepDelaySeconds = 300;
    private const int DefaultDisabledCheckIntervalSeconds = 300;
    private const int DefaultScheduleCheckIntervalSeconds = 60;
    private const int DefaultRetryDelaySeconds = 60;
    private const int MaximumDelaySeconds = 86_400;
    private const int MinimumLeaseDurationSeconds = 15;
    private const int MaximumLeaseDurationSeconds = 60;
    private const int MinimumLeaseRenewalIntervalSeconds = 5;
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(DefaultRetryDelaySeconds);
    private const int MaximumListingPageSize = 5_000;

    private readonly SemaphoreSlim _retentionSweepLock = new(1, 1);
    private DateTimeOffset _nextRetentionSweepUtc = DateTimeOffset.MinValue;

    /// <summary>
    /// Validates the cache-retention settings and starts the background cleanup loop.
    /// </summary>
    /// <param name="cancellationToken">The token that cancels startup.</param>
    /// <returns>A task that completes after the background loop has been started.</returns>
    /// <exception cref="InvalidOperationException">A cache-retention setting cannot be converted to its expected type.</exception>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _ = ResolveSettings();
        }
        catch (InvalidOperationException ex)
        {
            logger.LogCritical(
                ex,
                "{LogPrefix} Invalid cache retention configuration in section '{SectionPath}:CacheRetention'. Application startup is blocked.",
                LogPrefix,
                ImageSharpSectionPath);
            throw;
        }

        return base.StartAsync(cancellationToken);
    }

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
            if (!TryResolveSettings(out CacheRetentionRuntimeSettings? settings))
            {
                await Task.Delay(DefaultRetryDelay, stoppingToken).ConfigureAwait(false);
                continue;
            }

            if (!settings.Enabled)
            {
                await Task.Delay(settings.DisabledCheckInterval, stoppingToken).ConfigureAwait(false);
                continue;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (now < _nextRetentionSweepUtc)
            {
                // Waiting in bounded steps lets a reloaded configuration take effect before the next sweep.
                TimeSpan wait = _nextRetentionSweepUtc - now;
                if (wait > settings.ScheduleCheckInterval)
                {
                    wait = settings.ScheduleCheckInterval;
                }

                await Task.Delay(wait, stoppingToken).ConfigureAwait(false);
                continue;
            }

            await CleanupExpiredCacheIfNeededAsync(settings, stoppingToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Resolves the current settings without letting a configuration reloaded at runtime stop the host.
    /// </summary>
    /// <param name="settings">The resolved settings when the configuration is valid.</param>
    /// <returns><see langword="true"/> when the settings were resolved; otherwise <see langword="false"/>.</returns>
    internal bool TryResolveSettings([NotNullWhen(true)] out CacheRetentionRuntimeSettings? settings)
    {
        try
        {
            settings = ResolveSettings();
            return true;
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(
                ex,
                "{LogPrefix} Cache retention cleanup paused because section '{SectionPath}:CacheRetention' contains an invalid value. The configuration is read again in {RetryDelay}.",
                LogPrefix,
                ImageSharpSectionPath,
                DefaultRetryDelay);
            settings = null;
            return false;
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

        TimeSpan backlogSweepDelay = ReadSeconds(retentionSection, "BacklogSweepDelaySeconds", DefaultBacklogSweepDelaySeconds, 5, MaximumDelaySeconds);
        TimeSpan disabledCheckInterval = ReadSeconds(retentionSection, "DisabledCheckIntervalSeconds", DefaultDisabledCheckIntervalSeconds, 5, MaximumDelaySeconds);
        TimeSpan scheduleCheckInterval = ReadSeconds(retentionSection, "ScheduleCheckIntervalSeconds", DefaultScheduleCheckIntervalSeconds, 1, 3_600);
        TimeSpan retryDelay = ReadSeconds(retentionSection, "RetryDelaySeconds", DefaultRetryDelaySeconds, 5, 3_600);
        int leaseDurationSeconds = Math.Clamp(
            retentionSection.GetValue<int?>("LeaseDurationSeconds") ?? (int)AzureBlobRetentionLeaseTiming.Default.Duration.TotalSeconds,
            MinimumLeaseDurationSeconds,
            MaximumLeaseDurationSeconds);
        int leaseRenewalIntervalSeconds = Math.Clamp(
            retentionSection.GetValue<int?>("LeaseRenewalIntervalSeconds") ?? (int)AzureBlobRetentionLeaseTiming.Default.RenewalInterval.TotalSeconds,
            MinimumLeaseRenewalIntervalSeconds,
            leaseDurationSeconds - MinimumLeaseRenewalIntervalSeconds);
        AzureBlobRetentionLeaseTiming leaseTiming = new(
            TimeSpan.FromSeconds(leaseDurationSeconds),
            TimeSpan.FromSeconds(leaseRenewalIntervalSeconds));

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
                SweepJitterSeconds: sweepJitterSeconds)
            {
                BacklogSweepDelay = backlogSweepDelay,
                DisabledCheckInterval = disabledCheckInterval,
                ScheduleCheckInterval = scheduleCheckInterval,
                RetryDelay = retryDelay,
                LeaseTiming = leaseTiming
            };
        }

        bool enabled = retentionSection.GetValue<bool?>("Enabled") ?? false;
        int numberOfDays = Math.Clamp(
            retentionSection.GetValue<int?>("NumberOfDays") ?? 90,
            1,
            MaximumRetentionDays);
        int sweepIntervalHours = Math.Clamp(
            retentionSection.GetValue<int?>("SweepIntervalHours") ?? DefaultSweepIntervalHours,
            1,
            MaximumSweepIntervalHours);

        return new CacheRetentionRuntimeSettings(
            Enabled: enabled,
            ContainerName: containerName,
            ContainerRootPath: containerRootPath,
            MaxAge: TimeSpan.FromDays(numberOfDays),
            SweepInterval: TimeSpan.FromHours(sweepIntervalHours),
            MaxBlobsPerSweep: maxBlobsPerSweep,
            SweepJitterSeconds: sweepJitterSeconds)
        {
            BacklogSweepDelay = backlogSweepDelay,
            DisabledCheckInterval = disabledCheckInterval,
            ScheduleCheckInterval = scheduleCheckInterval,
            RetryDelay = retryDelay,
            LeaseTiming = leaseTiming
        };
    }

    /// <summary>
    /// Reads an optional interval expressed in seconds and clamps it to safe bounds.
    /// </summary>
    /// <param name="section">The cache-retention configuration section.</param>
    /// <param name="key">The configuration key.</param>
    /// <param name="defaultSeconds">The value used when the key is absent.</param>
    /// <param name="minimumSeconds">The smallest accepted value.</param>
    /// <param name="maximumSeconds">The largest accepted value.</param>
    /// <returns>The clamped interval.</returns>
    /// <exception cref="InvalidOperationException">The configured value cannot be converted to an integer.</exception>
    private static TimeSpan ReadSeconds(
        IConfigurationSection section,
        string key,
        int defaultSeconds,
        int minimumSeconds,
        int maximumSeconds) =>
        TimeSpan.FromSeconds(Math.Clamp(section.GetValue<int?>(key) ?? defaultSeconds, minimumSeconds, maximumSeconds));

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
                _nextRetentionSweepUtc = DateTimeOffset.UtcNow.Add(settings.RetryDelay);
                return;
            }

            BlobContainerClient containerClient = azureBlobOptions
                .Get(ImageSharpFileSystemName)
                .CreateBlobContainerClient();
            string cachePrefix = AzureBlobCachePath.ToListingPrefix(settings.ContainerRootPath);
            string leaseBlobName = $"{cachePrefix}{LeaseBlobFileName}";

            await using IAzureBlobRetentionLease? retentionLease = await leaseCoordinator
                .TryAcquireAsync(containerClient, leaseBlobName, cancellationToken, settings.LeaseTiming)
                .ConfigureAwait(false);
            if (retentionLease is null)
            {
                _nextRetentionSweepUtc = CalculateNextSweep(DateTimeOffset.UtcNow, settings.RetryDelay, settings.SweepJitterSeconds);
                return;
            }

            using CancellationTokenSource sweepCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                retentionLease.LeaseLostToken);
            bool backlogRemaining;
            try
            {
                backlogRemaining = await SweepExpiredBlobsAsync(
                    containerClient,
                    retentionLease,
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
                _nextRetentionSweepUtc = DateTimeOffset.UtcNow.Add(settings.RetryDelay);
                return;
            }

            // A sweep that stopped at MaxBlobsPerSweep resumes soon from its stored cursor, so a large cache is
            // covered in bounded steps instead of waiting a full interval between batches.
            TimeSpan nextDelay = backlogRemaining && settings.BacklogSweepDelay < settings.SweepInterval
                ? settings.BacklogSweepDelay
                : settings.SweepInterval;
            _nextRetentionSweepUtc = CalculateNextSweep(
                DateTimeOffset.UtcNow,
                nextDelay,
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

            _nextRetentionSweepUtc = DateTimeOffset.UtcNow.Add(settings.RetryDelay);
        }
        finally
        {
            _retentionSweepLock.Release();
        }
    }

    /// <summary>
    /// Deletes expired blobs from the cache prefix, resuming where the previous bounded sweep stopped.
    /// </summary>
    /// <param name="containerClient">The ImageSharp container client.</param>
    /// <param name="retentionLease">The active lease that stores the sweep cursor.</param>
    /// <param name="settings">The effective retention settings.</param>
    /// <param name="cachePrefix">The listing prefix of the cache root.</param>
    /// <param name="leaseBlobName">The coordination blob, which is never deleted.</param>
    /// <param name="cancellationToken">The token cancelled on shutdown or lease loss.</param>
    /// <returns><see langword="true"/> when the scan limit stopped the sweep before the end of the listing.</returns>
    private async Task<bool> SweepExpiredBlobsAsync(
        BlobContainerClient containerClient,
        IAzureBlobRetentionLease retentionLease,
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
        string? startCursor = await ReadSweepCursorAsync(retentionLease, cancellationToken).ConfigureAwait(false);
        string? cursor = startCursor;

        while (scannedCount < settings.MaxBlobsPerSweep)
        {
            int pageSize = Math.Min(MaximumListingPageSize, settings.MaxBlobsPerSweep - scannedCount);
            Page<BlobItem>? page;
            try
            {
                page = await ReadPageAsync(containerClient, cachePrefix, cursor, pageSize, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (RequestFailedException ex) when (ex.Status == 400 && cursor is not null && scannedCount == 0)
            {
                // A stored cursor can become invalid, for example after the storage account changes. Restart the
                // listing from the beginning instead of failing every future sweep.
                logger.LogWarning(
                    ex,
                    "{LogPrefix} The stored cache retention cursor was rejected. The sweep restarts from the beginning of '{CachePrefix}'.",
                    LogPrefix,
                    cachePrefix);
                cursor = null;
                continue;
            }

            if (page is null)
            {
                cursor = null;
                break;
            }

            // The service honors the page-size hint. When a page is larger anyway, the excess is skipped until the next
            // full cycle so that a single sweep never exceeds MaxBlobsPerSweep.
            foreach (BlobItem blob in page.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (scannedCount >= settings.MaxBlobsPerSweep)
                {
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

                bool? deleted = await TryDeleteExpiredBlobAsync(containerClient, blob.Name, cancellationToken)
                    .ConfigureAwait(false);
                if (deleted is null)
                {
                    failedCount++;
                }
                else if (deleted.Value)
                {
                    deletedCount++;
                }
            }

            cursor = string.IsNullOrEmpty(page.ContinuationToken) ? null : page.ContinuationToken;
            if (cursor is null)
            {
                break;
            }
        }

        bool scanLimitReached = cursor is not null;
        if (!string.Equals(cursor, startCursor, StringComparison.Ordinal))
        {
            await WriteSweepCursorAsync(retentionLease, cursor, cancellationToken).ConfigureAwait(false);
        }

        stopwatch.Stop();
        if (failedCount > 0)
        {
            logger.LogWarning(
                "{LogPrefix} Azure Blob cache retention sweep completed with deletion failures. Container={ContainerName}; Prefix={CachePrefix}; Scanned={ScannedCount}; Deleted={DeletedCount}; Failed={FailedCount}; LimitReached={ScanLimitReached}; Resumed={Resumed}; DurationMs={DurationMilliseconds}; MaxAge={MaxAge}.",
                LogPrefix,
                settings.ContainerName,
                cachePrefix,
                scannedCount,
                deletedCount,
                failedCount,
                scanLimitReached,
                startCursor is not null,
                stopwatch.ElapsedMilliseconds,
                settings.MaxAge);
        }

        return scanLimitReached;
    }

    private static async Task<Page<BlobItem>?> ReadPageAsync(
        BlobContainerClient containerClient,
        string cachePrefix,
        string? cursor,
        int pageSize,
        CancellationToken cancellationToken)
    {
        await foreach (Page<BlobItem> page in containerClient
            .GetBlobsAsync(prefix: cachePrefix, cancellationToken: cancellationToken)
            .AsPages(cursor, pageSize)
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            return page;
        }

        return null;
    }

    /// <summary>
    /// Deletes one expired blob and isolates Azure failures so the sweep can continue.
    /// </summary>
    /// <returns><see langword="true"/> when deleted, <see langword="false"/> when already gone, or <see langword="null"/> on failure.</returns>
    private async Task<bool?> TryDeleteExpiredBlobAsync(
        BlobContainerClient containerClient,
        string blobName,
        CancellationToken cancellationToken)
    {
        try
        {
            Response<bool> result = await containerClient
                .DeleteBlobIfExistsAsync(blobName, DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return result.Value;
        }
        catch (RequestFailedException ex)
        {
            logger.LogWarning(
                ex,
                "{LogPrefix} Unable to delete expired ImageSharp cache blob '{BlobName}'.",
                LogPrefix,
                blobName);
            return null;
        }
    }

    private async Task<string?> ReadSweepCursorAsync(
        IAzureBlobRetentionLease retentionLease,
        CancellationToken cancellationToken)
    {
        try
        {
            return await retentionLease.ReadSweepCursorAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (RequestFailedException ex)
        {
            logger.LogWarning(
                ex,
                "{LogPrefix} Unable to read the cache retention cursor. The sweep starts from the beginning of the cache.",
                LogPrefix);
            return null;
        }
    }

    private async Task WriteSweepCursorAsync(
        IAzureBlobRetentionLease retentionLease,
        string? cursor,
        CancellationToken cancellationToken)
    {
        try
        {
            await retentionLease.WriteSweepCursorAsync(cursor, cancellationToken).ConfigureAwait(false);
        }
        catch (RequestFailedException ex)
        {
            logger.LogWarning(
                ex,
                "{LogPrefix} Unable to store the cache retention cursor. The next sweep resumes from the previous position.",
                LogPrefix);
        }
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

    /// <summary>
    /// Effective cache-retention settings resolved from configuration for one loop iteration.
    /// </summary>
    /// <param name="Enabled">Whether cleanup runs.</param>
    /// <param name="ContainerName">The ImageSharp cache container.</param>
    /// <param name="ContainerRootPath">The normalized cache root inside the container.</param>
    /// <param name="MaxAge">The age after which a cache blob is deleted.</param>
    /// <param name="SweepInterval">The delay between complete sweeps.</param>
    /// <param name="MaxBlobsPerSweep">The maximum number of blobs examined by one sweep.</param>
    /// <param name="SweepJitterSeconds">The maximum random delay added to each schedule.</param>
    internal sealed record CacheRetentionRuntimeSettings(
        bool Enabled,
        string ContainerName,
        string ContainerRootPath,
        TimeSpan MaxAge,
        TimeSpan SweepInterval,
        int MaxBlobsPerSweep,
        int SweepJitterSeconds)
    {
        /// <summary>
        /// Gets the delay before the next sweep when the previous one stopped at <see cref="MaxBlobsPerSweep"/>.
        /// </summary>
        public TimeSpan BacklogSweepDelay { get; init; } = TimeSpan.FromSeconds(DefaultBacklogSweepDelaySeconds);

        /// <summary>
        /// Gets the delay between configuration checks while cleanup is disabled.
        /// </summary>
        public TimeSpan DisabledCheckInterval { get; init; } = TimeSpan.FromSeconds(DefaultDisabledCheckIntervalSeconds);

        /// <summary>
        /// Gets the longest wait between configuration checks while a sweep is scheduled.
        /// </summary>
        public TimeSpan ScheduleCheckInterval { get; init; } = TimeSpan.FromSeconds(DefaultScheduleCheckIntervalSeconds);

        /// <summary>
        /// Gets the delay before a new attempt after a failed or skipped sweep.
        /// </summary>
        public TimeSpan RetryDelay { get; init; } = DefaultRetryDelay;

        /// <summary>
        /// Gets the duration and renewal interval of the distributed retention lease.
        /// </summary>
        public AzureBlobRetentionLeaseTiming LeaseTiming { get; init; } = AzureBlobRetentionLeaseTiming.Default;
    }
}

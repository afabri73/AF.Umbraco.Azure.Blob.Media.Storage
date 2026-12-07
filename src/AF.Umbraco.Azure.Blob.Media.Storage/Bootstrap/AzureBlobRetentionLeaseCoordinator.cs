using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Microsoft.Extensions.Logging;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Bootstrap;

/// <summary>
/// Coordinates cache-retention sweeps across application instances by using a renewable Azure Blob lease.
/// </summary>
internal interface IAzureBlobRetentionLeaseCoordinator
{
    /// <summary>
    /// Attempts to acquire the retention lease without waiting for another instance.
    /// </summary>
    /// <param name="containerClient">The configured ImageSharp container client.</param>
    /// <param name="leaseBlobName">The blob used to coordinate the sweep.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="timing">The lease duration and renewal interval, or <see langword="null"/> for the defaults.</param>
    /// <returns>An asynchronous lease handle, or <see langword="null"/> when another instance owns the lease.</returns>
    Task<IAzureBlobRetentionLease?> TryAcquireAsync(
        BlobContainerClient containerClient,
        string leaseBlobName,
        CancellationToken cancellationToken,
        AzureBlobRetentionLeaseTiming? timing = null);
}

/// <summary>
/// Defines how long the retention lease is held and how often it is renewed.
/// </summary>
/// <param name="Duration">The lease duration. Azure Blob Storage accepts finite leases from 15 to 60 seconds.</param>
/// <param name="RenewalInterval">The renewal interval, which must be shorter than <paramref name="Duration"/>.</param>
internal sealed record AzureBlobRetentionLeaseTiming(TimeSpan Duration, TimeSpan RenewalInterval)
{
    /// <summary>
    /// Gets the default timing: a 60-second lease renewed every 30 seconds.
    /// </summary>
    public static AzureBlobRetentionLeaseTiming Default { get; } = new(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(30));
}

/// <summary>
/// Represents an acquired retention lease and signals when exclusive ownership can no longer be guaranteed.
/// </summary>
internal interface IAzureBlobRetentionLease : IAsyncDisposable
{
    /// <summary>
    /// Gets a token that is cancelled when renewal fails and the active sweep must stop.
    /// </summary>
    CancellationToken LeaseLostToken { get; }

    /// <summary>
    /// Reads the listing position where the previous bounded sweep stopped.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The stored continuation token, or <see langword="null"/> when the next sweep starts from the beginning.</returns>
    Task<string?> ReadSweepCursorAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Stores the listing position where the next bounded sweep must resume.
    /// </summary>
    /// <param name="cursor">The continuation token, or <see langword="null"/> to restart from the beginning.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that completes after the cursor has been stored under the active lease.</returns>
    Task WriteSweepCursorAsync(string? cursor, CancellationToken cancellationToken);
}

/// <summary>
/// Azure Blob implementation of the distributed retention lease coordinator.
/// </summary>
/// <param name="logger">The structured logger for lease diagnostics.</param>
internal sealed class AzureBlobRetentionLeaseCoordinator(
    ILogger<AzureBlobRetentionLeaseCoordinator> logger) : IAzureBlobRetentionLeaseCoordinator
{
    private const string LogPrefix = "[AFUABMS]";

    /// <inheritdoc/>
    public async Task<IAzureBlobRetentionLease?> TryAcquireAsync(
        BlobContainerClient containerClient,
        string leaseBlobName,
        CancellationToken cancellationToken,
        AzureBlobRetentionLeaseTiming? timing = null)
    {
        AzureBlobRetentionLeaseTiming leaseTiming = timing ?? AzureBlobRetentionLeaseTiming.Default;
        BlobClient leaseBlobClient = containerClient.GetBlobClient(leaseBlobName);

        try
        {
            await leaseBlobClient
                .UploadAsync(BinaryData.FromString("AF Umbraco Azure Blob cache-retention lease"), overwrite: false, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (RequestFailedException ex) when (IsCoordinationBlobProvisioningContention(ex))
        {
            // The coordination blob is intentionally shared by all instances using this cache root.
        }

        BlobLeaseClient leaseClient = leaseBlobClient.GetBlobLeaseClient();
        try
        {
            await leaseClient.AcquireAsync(leaseTiming.Duration, cancellationToken: cancellationToken).ConfigureAwait(false);
            return new RenewableBlobLease(leaseBlobClient, leaseClient, leaseTiming.RenewalInterval, logger);
        }
        catch (RequestFailedException ex) when (IsLeaseAcquisitionContention(ex))
        {
            // Another instance owns the lease: skipping the sweep is the expected outcome and is not logged.
            return null;
        }
    }

    /// <summary>
    /// Determines whether provisioning found the shared coordination blob already created or leased.
    /// </summary>
    /// <param name="exception">The Azure Blob service failure.</param>
    /// <returns><see langword="true"/> only for expected provisioning contention.</returns>
    internal static bool IsCoordinationBlobProvisioningContention(RequestFailedException exception) =>
        (exception.Status == 409 && exception.ErrorCode == BlobErrorCode.BlobAlreadyExists.ToString()) ||
        (exception.Status == 412 && exception.ErrorCode == BlobErrorCode.LeaseIdMissing.ToString());

    /// <summary>
    /// Determines whether lease acquisition found an existing active lease owner.
    /// </summary>
    /// <param name="exception">The Azure Blob service failure.</param>
    /// <returns><see langword="true"/> only for expected lease-acquisition contention.</returns>
    internal static bool IsLeaseAcquisitionContention(RequestFailedException exception) =>
        exception.Status == 409 && exception.ErrorCode == BlobErrorCode.LeaseAlreadyPresent.ToString();

    /// <summary>
    /// Gets the metadata key that stores the base64-encoded sweep continuation token on the lease blob.
    /// </summary>
    internal const string SweepCursorMetadataKey = "afsweepcursor";

    /// <summary>
    /// Encodes a continuation token so that it is always a valid ASCII metadata value.
    /// </summary>
    /// <param name="cursor">The continuation token.</param>
    /// <returns>The encoded metadata value.</returns>
    internal static string EncodeSweepCursor(string cursor) => Convert.ToBase64String(Encoding.UTF8.GetBytes(cursor));

    /// <summary>
    /// Decodes a stored continuation token and ignores values that cannot be decoded.
    /// </summary>
    /// <param name="value">The stored metadata value.</param>
    /// <returns>The continuation token, or <see langword="null"/> when no valid cursor is stored.</returns>
    internal static string? DecodeSweepCursor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            string cursor = Encoding.UTF8.GetString(Convert.FromBase64String(value));
            return string.IsNullOrWhiteSpace(cursor) ? null : cursor;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private sealed class RenewableBlobLease : IAzureBlobRetentionLease
    {
        private readonly BlobClient _leaseBlobClient;
        private readonly BlobLeaseClient _leaseClient;
        private readonly TimeSpan _renewalInterval;
        private readonly ILogger _logger;
        private readonly CancellationTokenSource _leaseLostCancellation = new();
        private readonly CancellationTokenSource _renewalCancellation = new();
        private readonly Task _renewalTask;

        public RenewableBlobLease(
            BlobClient leaseBlobClient,
            BlobLeaseClient leaseClient,
            TimeSpan renewalInterval,
            ILogger logger)
        {
            _leaseBlobClient = leaseBlobClient;
            _leaseClient = leaseClient;
            _renewalInterval = renewalInterval;
            _logger = logger;
            _renewalTask = RenewUntilReleasedAsync(_renewalCancellation.Token);
        }

        public CancellationToken LeaseLostToken => _leaseLostCancellation.Token;

        public async Task<string?> ReadSweepCursorAsync(CancellationToken cancellationToken)
        {
            Response<BlobProperties> properties = await _leaseBlobClient
                .GetPropertiesAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            return properties.Value.Metadata.TryGetValue(SweepCursorMetadataKey, out string? value)
                ? DecodeSweepCursor(value)
                : null;
        }

        public async Task WriteSweepCursorAsync(string? cursor, CancellationToken cancellationToken)
        {
            Dictionary<string, string> metadata = new(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(cursor))
            {
                metadata[SweepCursorMetadataKey] = EncodeSweepCursor(cursor);
            }

            await _leaseBlobClient
                .SetMetadataAsync(
                    metadata,
                    new BlobRequestConditions { LeaseId = _leaseClient.LeaseId },
                    cancellationToken)
                .ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            await _renewalCancellation.CancelAsync().ConfigureAwait(false);

            try
            {
                await _renewalTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected when the sweep releases the renewable lease.
            }

            try
            {
                if (!_leaseLostCancellation.IsCancellationRequested)
                {
                    try
                    {
                        await _leaseClient.ReleaseAsync(cancellationToken: CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (RequestFailedException ex)
                    {
                        _logger.LogWarning(
                            ex,
                            "{LogPrefix} Unable to release the cache-retention lease. The finite lease will expire automatically.",
                            LogPrefix);
                    }
                }
            }
            finally
            {
                _leaseLostCancellation.Dispose();
                _renewalCancellation.Dispose();
            }
        }

        private async Task RenewUntilReleasedAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(_renewalInterval, cancellationToken).ConfigureAwait(false);

                try
                {
                    await _leaseClient.RenewAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "{LogPrefix} Unable to renew the cache-retention lease. Exclusive ownership can no longer be guaranteed and the active sweep will be cancelled.",
                        LogPrefix);
                    await _leaseLostCancellation.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
    }
}

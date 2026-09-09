using System;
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
    /// <returns>An asynchronous lease handle, or <see langword="null"/> when another instance owns the lease.</returns>
    Task<IAzureBlobRetentionLease?> TryAcquireAsync(
        BlobContainerClient containerClient,
        string leaseBlobName,
        CancellationToken cancellationToken);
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
}

/// <summary>
/// Azure Blob implementation of the distributed retention lease coordinator.
/// </summary>
/// <param name="logger">The structured logger for lease diagnostics.</param>
internal sealed class AzureBlobRetentionLeaseCoordinator(
    ILogger<AzureBlobRetentionLeaseCoordinator> logger) : IAzureBlobRetentionLeaseCoordinator
{
    private const string LogPrefix = "[AFUABMS]";
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LeaseRenewInterval = TimeSpan.FromSeconds(30);

    /// <inheritdoc/>
    public async Task<IAzureBlobRetentionLease?> TryAcquireAsync(
        BlobContainerClient containerClient,
        string leaseBlobName,
        CancellationToken cancellationToken)
    {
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
            await leaseClient.AcquireAsync(LeaseDuration, cancellationToken: cancellationToken).ConfigureAwait(false);
            return new RenewableBlobLease(leaseClient, logger);
        }
        catch (RequestFailedException ex) when (IsLeaseAcquisitionContention(ex))
        {
            logger.LogDebug(
                "{LogPrefix} Cache retention sweep skipped because another instance owns lease blob '{LeaseBlobName}' ({Status}/{ErrorCode}).",
                LogPrefix,
                leaseBlobName,
                ex.Status,
                ex.ErrorCode);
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

    private sealed class RenewableBlobLease : IAzureBlobRetentionLease
    {
        private readonly BlobLeaseClient _leaseClient;
        private readonly ILogger _logger;
        private readonly CancellationTokenSource _leaseLostCancellation = new();
        private readonly CancellationTokenSource _renewalCancellation = new();
        private readonly Task _renewalTask;

        public RenewableBlobLease(BlobLeaseClient leaseClient, ILogger logger)
        {
            _leaseClient = leaseClient;
            _logger = logger;
            _renewalTask = RenewUntilReleasedAsync(_renewalCancellation.Token);
        }

        public CancellationToken LeaseLostToken => _leaseLostCancellation.Token;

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
                await Task.Delay(LeaseRenewInterval, cancellationToken).ConfigureAwait(false);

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

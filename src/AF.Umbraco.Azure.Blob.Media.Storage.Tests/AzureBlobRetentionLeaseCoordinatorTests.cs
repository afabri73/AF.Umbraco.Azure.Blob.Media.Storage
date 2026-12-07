using AF.Umbraco.Azure.Blob.Media.Storage.Bootstrap;
using Azure;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Tests;

/// <summary>
/// Verifies classification of expected Azure Blob lease-contention responses.
/// </summary>
public sealed class AzureBlobRetentionLeaseCoordinatorTests
{
    /// <summary>
    /// Verifies that only the expected blob-provisioning responses are treated as normal contention.
    /// </summary>
    /// <param name="status">The HTTP response status.</param>
    /// <param name="errorCode">The Azure Blob service error code.</param>
    /// <param name="expected">Whether the response represents normal provisioning contention.</param>
    [Theory]
    [InlineData(409, "BlobAlreadyExists", true)]
    [InlineData(412, "LeaseIdMissing", true)]
    [InlineData(409, "ContainerBeingDeleted", false)]
    [InlineData(412, "LeaseLost", false)]
    public void IsCoordinationBlobProvisioningContention_ClassifiesExpectedErrors(
        int status,
        string errorCode,
        bool expected)
    {
        RequestFailedException exception = new(status, "Azure Blob request failed.", errorCode, null);

        bool result = AzureBlobRetentionLeaseCoordinator.IsCoordinationBlobProvisioningContention(exception);

        Assert.Equal(expected, result);
    }

    /// <summary>
    /// Verifies that only an existing active lease is treated as normal acquisition contention.
    /// </summary>
    /// <param name="status">The HTTP response status.</param>
    /// <param name="errorCode">The Azure Blob service error code.</param>
    /// <param name="expected">Whether the response represents normal lease-acquisition contention.</param>
    [Theory]
    [InlineData(409, "LeaseAlreadyPresent", true)]
    [InlineData(409, "BlobAlreadyExists", false)]
    [InlineData(412, "LeaseIdMissing", false)]
    public void IsLeaseAcquisitionContention_ClassifiesExpectedErrors(
        int status,
        string errorCode,
        bool expected)
    {
        RequestFailedException exception = new(status, "Azure Blob request failed.", errorCode, null);

        bool result = AzureBlobRetentionLeaseCoordinator.IsLeaseAcquisitionContention(exception);

        Assert.Equal(expected, result);
    }

    /// <summary>
    /// Verifies that continuation tokens survive the metadata encoding unchanged.
    /// </summary>
    /// <param name="cursor">The continuation token.</param>
    [Theory]
    [InlineData("cache/next.jpg")]
    [InlineData("2!76!MDAwMDIzIWNhY2hlL2ltYWdlLmpwZyEwMDAwMjgh")]
    [InlineData("marker with spaces/+=?&")]
    public void SweepCursor_RoundTripsThroughMetadataEncoding(string cursor)
    {
        string encoded = AzureBlobRetentionLeaseCoordinator.EncodeSweepCursor(cursor);

        Assert.All(encoded, character => Assert.True(char.IsAscii(character)));
        Assert.Equal(cursor, AzureBlobRetentionLeaseCoordinator.DecodeSweepCursor(encoded));
    }

    /// <summary>
    /// Verifies that missing or corrupt stored cursors restart the listing instead of failing the sweep.
    /// </summary>
    /// <param name="value">The stored metadata value.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64!")]
    public void DecodeSweepCursor_MissingOrCorruptValue_ReturnsNull(string? value)
    {
        Assert.Null(AzureBlobRetentionLeaseCoordinator.DecodeSweepCursor(value));
    }
}

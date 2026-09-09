using AF.Umbraco.Azure.Blob.Media.Storage.Bootstrap;
using Azure;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Umbraco.StorageProviders.AzureBlob.IO;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Tests;

/// <summary>
/// Verifies Managed Identity, data-plane RBAC, and validate-only startup behavior against Azure Blob Storage.
/// </summary>
public sealed class AzureBlobManagedIdentityTests
{
    private const string BlobServiceUriEnvironmentVariable = "AFUABMS_AZURE_BLOB_SERVICE_URI";
    private const string MediaContainerEnvironmentVariable = "AFUABMS_AZURE_MEDIA_CONTAINER";
    private const string CacheContainerEnvironmentVariable = "AFUABMS_AZURE_CACHE_CONTAINER";
    private const string ManagedIdentityClientIdEnvironmentVariable = "AFUABMS_AZURE_MANAGED_IDENTITY_CLIENT_ID";
    private const string MediaFileSystemName = "Media";
    private const string ImageSharpFileSystemName = "ImageSharp";

    /// <summary>
    /// Verifies that Managed Identity can validate pre-provisioned containers, cannot trigger container creation in
    /// validate-only mode, and has the blob data operations required by the package.
    /// </summary>
    [AzureManagedIdentityFact]
    [Trait("Category", "AzureManagedIdentity")]
    public async Task ManagedIdentity_ValidateOnlyAndRequiredBlobOperations_Succeed()
    {
        Uri blobServiceUri = GetRequiredBlobServiceUri();
        string mediaContainerName = GetRequiredEnvironmentVariable(MediaContainerEnvironmentVariable);
        string cacheContainerName = GetRequiredEnvironmentVariable(CacheContainerEnvironmentVariable);
        ManagedIdentityCredential credential = CreateCredential();

        Dictionary<string, AzureBlobFileSystemOptions> configuredOptions = CreateOptions(
            blobServiceUri,
            mediaContainerName,
            cacheContainerName,
            credential);
        AzureBlobStartupConnectivityHostedService service = CreateValidateOnlyService(configuredOptions);

        await service.StartAsync(CancellationToken.None);

        string missingContainerName = $"afuabms-missing-{Guid.NewGuid():N}";
        Dictionary<string, AzureBlobFileSystemOptions> missingContainerOptions = CreateOptions(
            blobServiceUri,
            mediaContainerName,
            missingContainerName,
            credential);
        AzureBlobStartupConnectivityHostedService missingContainerService = CreateValidateOnlyService(
            missingContainerOptions);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => missingContainerService.StartAsync(CancellationToken.None));

        BlobContainerClient missingContainer = missingContainerOptions[ImageSharpFileSystemName]
            .CreateBlobContainerClient();
        Response<bool> missingContainerExists = await missingContainer.ExistsAsync();
        Assert.False(missingContainerExists.Value);

        await VerifyRequiredBlobOperationsAsync(
            configuredOptions[MediaFileSystemName].CreateBlobContainerClient(),
            "media");
        await VerifyRequiredBlobOperationsAsync(
            configuredOptions[ImageSharpFileSystemName].CreateBlobContainerClient(),
            "cache");
    }

    private static ManagedIdentityCredential CreateCredential()
    {
        string? clientId = Environment.GetEnvironmentVariable(ManagedIdentityClientIdEnvironmentVariable);
        ManagedIdentityId managedIdentityId = string.IsNullOrWhiteSpace(clientId)
            ? ManagedIdentityId.SystemAssigned
            : ManagedIdentityId.FromUserAssignedClientId(clientId);

        return new ManagedIdentityCredential(managedIdentityId);
    }

    private static Dictionary<string, AzureBlobFileSystemOptions> CreateOptions(
        Uri blobServiceUri,
        string mediaContainerName,
        string cacheContainerName,
        ManagedIdentityCredential credential) =>
        new(StringComparer.Ordinal)
        {
            [MediaFileSystemName] = CreateOptions(blobServiceUri, mediaContainerName, credential),
            [ImageSharpFileSystemName] = CreateOptions(blobServiceUri, cacheContainerName, credential)
        };

    private static AzureBlobFileSystemOptions CreateOptions(
        Uri blobServiceUri,
        string containerName,
        ManagedIdentityCredential credential)
    {
        AzureBlobFileSystemOptions options = new()
        {
            ConnectionString = blobServiceUri.AbsoluteUri,
            ContainerName = containerName,
            VirtualPath = "~/media"
        };
        options.TryCreateBlobContainerClientUsingUri(uri => new BlobContainerClient(uri, credential));
        return options;
    }

    private static AzureBlobStartupConnectivityHostedService CreateValidateOnlyService(
        IReadOnlyDictionary<string, AzureBlobFileSystemOptions> namedOptions)
    {
        Dictionary<string, string?> settings = new()
        {
            ["AFUABMS:Startup:Mode"] = "ValidateOnly",
            ["Umbraco:Storage:AzureBlob:Media:ConnectionString"] = namedOptions[MediaFileSystemName].ConnectionString,
            ["Umbraco:Storage:AzureBlob:Media:ContainerName"] = namedOptions[MediaFileSystemName].ContainerName,
            ["Umbraco:Storage:AzureBlob:ImageSharp:ConnectionString"] = namedOptions[ImageSharpFileSystemName].ConnectionString,
            ["Umbraco:Storage:AzureBlob:ImageSharp:ContainerName"] = namedOptions[ImageSharpFileSystemName].ContainerName
        };
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        return new AzureBlobStartupConnectivityHostedService(
            configuration,
            new NamedOptionsMonitor<AzureBlobFileSystemOptions>(namedOptions),
            NullLogger<AzureBlobStartupConnectivityHostedService>.Instance);
    }

    private static async Task VerifyRequiredBlobOperationsAsync(
        BlobContainerClient container,
        string targetName)
    {
        BlobClient blob = container.GetBlobClient($"afuabms-verification/{targetName}-{Guid.NewGuid():N}.txt");
        BlobLeaseClient leaseClient = blob.GetBlobLeaseClient();
        string? leaseId = null;

        try
        {
            await blob.UploadAsync(BinaryData.FromString("AFUABMS Managed Identity verification"));
            Response<BlobDownloadResult> download = await blob.DownloadContentAsync();
            Assert.Equal("AFUABMS Managed Identity verification", download.Value.Content.ToString());

            Response<BlobLease> lease = await leaseClient.AcquireAsync(TimeSpan.FromSeconds(15));
            leaseId = lease.Value.LeaseId;

            Response<bool> deleted = await blob.DeleteIfExistsAsync(
                DeleteSnapshotsOption.IncludeSnapshots,
                new BlobRequestConditions { LeaseId = leaseId });
            Assert.True(deleted.Value);
            leaseId = null;
        }
        finally
        {
            BlobRequestConditions? conditions = leaseId is null
                ? null
                : new BlobRequestConditions { LeaseId = leaseId };
            await blob.DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, conditions);
        }
    }

    private static Uri GetRequiredBlobServiceUri()
    {
        string value = GetRequiredEnvironmentVariable(BlobServiceUriEnvironmentVariable);
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                $"{BlobServiceUriEnvironmentVariable} must be an absolute HTTPS Blob service URI.");
        }

        return uri;
    }

    private static string GetRequiredEnvironmentVariable(string variableName) =>
        Environment.GetEnvironmentVariable(variableName)
        ?? throw new InvalidOperationException($"Environment variable {variableName} is required.");

    private sealed class NamedOptionsMonitor<TOptions>(IReadOnlyDictionary<string, TOptions> namedOptions)
        : IOptionsMonitor<TOptions>
    {
        public TOptions CurrentValue => Get(Options.DefaultName);

        public TOptions Get(string? name)
        {
            string resolvedName = name ?? Options.DefaultName;
            return namedOptions.TryGetValue(resolvedName, out TOptions? value)
                ? value
                : throw new InvalidOperationException($"No options are registered with name '{resolvedName}'.");
        }

        public IDisposable? OnChange(Action<TOptions, string?> listener) => null;
    }
}

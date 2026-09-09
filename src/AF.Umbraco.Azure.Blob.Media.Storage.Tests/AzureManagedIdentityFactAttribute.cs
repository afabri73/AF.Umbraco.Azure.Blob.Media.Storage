namespace AF.Umbraco.Azure.Blob.Media.Storage.Tests;

/// <summary>
/// Marks a test that requires an Azure-hosted managed identity and pre-provisioned Blob containers.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class AzureManagedIdentityFactAttribute : FactAttribute
{
    private static readonly string[] RequiredEnvironmentVariables =
    [
        "AFUABMS_AZURE_BLOB_SERVICE_URI",
        "AFUABMS_AZURE_MEDIA_CONTAINER",
        "AFUABMS_AZURE_CACHE_CONTAINER"
    ];

    /// <summary>
    /// Initializes the attribute and skips discovery when the Azure target is not configured.
    /// </summary>
    public AzureManagedIdentityFactAttribute()
    {
        string[] missingVariables = RequiredEnvironmentVariables
            .Where(variable => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
            .ToArray();

        if (missingVariables.Length > 0)
        {
            Skip = $"Set {string.Join(", ", missingVariables)} on an Azure host with Managed Identity to run this test.";
        }
    }
}

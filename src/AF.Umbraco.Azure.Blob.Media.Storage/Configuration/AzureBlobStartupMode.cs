namespace AF.Umbraco.Azure.Blob.Media.Storage.Configuration;

/// <summary>
/// Defines how Azure Blob containers are handled during application startup.
/// </summary>
internal enum AzureBlobStartupMode
{
    /// <summary>
    /// Creates a configured container when it does not already exist.
    /// </summary>
    CreateIfMissing,

    /// <summary>
    /// Verifies that a configured container exists without attempting to create it.
    /// </summary>
    ValidateOnly
}

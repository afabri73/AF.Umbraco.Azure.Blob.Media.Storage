namespace AF.Umbraco.Azure.Blob.Media.Storage.Tests;

/// <summary>
/// Marks a test that requires an explicit Azurite connection string.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class AzuriteFactAttribute : FactAttribute
{
    private const string ConnectionStringEnvironmentVariable = "AFUABMS_AZURITE_CONNECTION_STRING";

    /// <summary>
    /// Initializes the attribute and skips discovery when Azurite is not configured.
    /// </summary>
    public AzuriteFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable)))
        {
            Skip = $"Set {ConnectionStringEnvironmentVariable} to run Azurite integration tests.";
        }
    }
}

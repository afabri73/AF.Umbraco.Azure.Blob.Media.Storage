using System;
using System.Threading;
using System.Threading.Tasks;
using AF.Umbraco.Azure.Blob.Media.Storage.Configuration;
using Azure;
using Azure.Storage.Blobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Umbraco.StorageProviders.AzureBlob.IO;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Bootstrap;

/// <summary>
/// Performs startup fail-fast validation for Azure Blob configuration and container access.
/// </summary>
/// <param name="configuration">The application configuration containing the named Azure Blob sections.</param>
/// <param name="azureBlobOptions">The named options configured by the official Azure Blob provider.</param>
/// <param name="logger">The structured logger for startup diagnostics.</param>
internal sealed class AzureBlobStartupConnectivityHostedService(
    IConfiguration configuration,
    IOptionsMonitor<AzureBlobFileSystemOptions> azureBlobOptions,
    ILogger<AzureBlobStartupConnectivityHostedService> logger) : IHostedService
{
    private const string LogPrefix = "[AFUABMS]";
    private const string StorageSectionPath = "Umbraco:Storage:AzureBlob";
    private const string StartupModeSettingPath = "AFUABMS:Startup:Mode";
    private const string MediaFileSystemName = "Media";
    private const string ImageSharpFileSystemName = "ImageSharp";

    /// <summary>
    /// Validates configured Azure Blob sections and verifies access to both required containers.
    /// </summary>
    /// <param name="cancellationToken">The token that cancels startup validation.</param>
    /// <returns>A task that completes after both storage sections and containers have been validated.</returns>
    /// <exception cref="InvalidOperationException">A required setting is missing, the startup mode is invalid, or a required container does not exist.</exception>
    /// <exception cref="RequestFailedException">Azure Storage rejects a container request.</exception>
    /// <exception cref="FormatException">A configured endpoint or connection string is malformed.</exception>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        AzureBlobStartupMode startupMode = ResolveStartupMode();

        await ValidateContainerAsync(MediaFileSystemName, startupMode, cancellationToken).ConfigureAwait(false);
        await ValidateContainerAsync(ImageSharpFileSystemName, startupMode, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// No-op stop method required by <see cref="IHostedService"/>.
    /// </summary>
    /// <param name="cancellationToken">The token supplied by the host during shutdown.</param>
    /// <returns>A completed task.</returns>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private AzureBlobStartupMode ResolveStartupMode()
    {
        string? configuredMode = configuration[StartupModeSettingPath];
        if (string.IsNullOrWhiteSpace(configuredMode))
        {
            return AzureBlobStartupMode.CreateIfMissing;
        }

        if (Enum.TryParse(configuredMode, ignoreCase: true, out AzureBlobStartupMode mode) &&
            Enum.IsDefined(mode))
        {
            return mode;
        }

        string message = $"{LogPrefix} Invalid Azure Blob startup mode '{configuredMode}'. Allowed values are '{AzureBlobStartupMode.CreateIfMissing}' and '{AzureBlobStartupMode.ValidateOnly}'.";
        logger.LogCritical("{Message}", message);
        throw new InvalidOperationException(message);
    }

    private async Task ValidateContainerAsync(
        string fileSystemName,
        AzureBlobStartupMode startupMode,
        CancellationToken cancellationToken)
    {
        AzureBlobFileSystemOptions options = GetRequiredOptions(fileSystemName);

        try
        {
            BlobContainerClient containerClient = options.CreateBlobContainerClient();

            if (startupMode == AzureBlobStartupMode.CreateIfMissing)
            {
                await containerClient.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                logger.LogInformation(
                    "{LogPrefix} Azure Blob container '{ContainerName}' is available for section '{SectionName}'. Mode={StartupMode}.",
                    LogPrefix,
                    options.ContainerName,
                    fileSystemName,
                    startupMode);
                return;
            }

            Response<bool> exists = await containerClient.ExistsAsync(cancellationToken).ConfigureAwait(false);
            if (!exists.Value)
            {
                string message = $"{LogPrefix} Required Azure Blob container '{options.ContainerName}' for section '{fileSystemName}' does not exist and startup mode is '{AzureBlobStartupMode.ValidateOnly}'.";
                logger.LogCritical("{Message}", message);
                throw new InvalidOperationException(message);
            }

            logger.LogInformation(
                "{LogPrefix} Azure Blob container '{ContainerName}' is accessible for section '{SectionName}'. Mode={StartupMode}.",
                LogPrefix,
                options.ContainerName,
                fileSystemName,
                startupMode);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is RequestFailedException or FormatException or ArgumentException or InvalidOperationException)
        {
            logger.LogCritical(
                ex,
                "{LogPrefix} Azure Blob startup validation failed for container '{ContainerName}' in section '{SectionName}'. Mode={StartupMode}. Application startup is blocked.",
                LogPrefix,
                options.ContainerName,
                fileSystemName,
                startupMode);
            throw;
        }
    }

    private AzureBlobFileSystemOptions GetRequiredOptions(string fileSystemName)
    {
        string sectionPath = $"{StorageSectionPath}:{fileSystemName}";
        if (!configuration.GetSection(sectionPath).Exists())
        {
            string message = $"{LogPrefix} Missing required configuration section '{sectionPath}'. Application startup is blocked.";
            logger.LogCritical("{Message}", message);
            throw new InvalidOperationException(message);
        }

        AzureBlobFileSystemOptions options = azureBlobOptions.Get(fileSystemName);
        ValidateRequiredValue(options.ConnectionString, $"{sectionPath}:ConnectionString");
        ValidateRequiredValue(options.ContainerName, $"{sectionPath}:ContainerName");
        return options;
    }

    private void ValidateRequiredValue(string? value, string settingPath)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        string message = $"{LogPrefix} Missing required setting '{settingPath}'. Application startup is blocked.";
        logger.LogCritical("{Message}", message);
        throw new InvalidOperationException(message);
    }
}

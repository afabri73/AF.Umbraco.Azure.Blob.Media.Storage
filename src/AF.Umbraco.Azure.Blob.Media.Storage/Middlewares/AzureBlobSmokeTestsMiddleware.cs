using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Umbraco.StorageProviders.AzureBlob.IO;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Middlewares
{
    /// <summary>
    /// Exposes opt-in diagnostic endpoints for liveness and basic media storage I/O checks.
    /// Active only in the Development environment when registered by the composer with <c>AF_SMOKE_TESTS=1</c>.
    /// </summary>
    /// <param name="fileSystemProvider">The provider used to resolve the configured media filesystem.</param>
    /// <param name="hostEnvironment">The host environment used to prevent diagnostics from running outside Development.</param>
    /// <param name="logger">The structured logger for smoke-test failures and cleanup warnings.</param>
    public class AzureBlobSmokeTestsMiddleware(
        IAzureBlobFileSystemProvider fileSystemProvider,
        IHostEnvironment hostEnvironment,
        ILogger<AzureBlobSmokeTestsMiddleware> logger) : IMiddleware
    {
        private const string LogPrefix = "[AFUABMS]";

        /// <summary>
        /// Handles smoke endpoints and delegates non-smoke requests to the next middleware.
        /// </summary>
        /// <param name="context">The current HTTP request and response context.</param>
        /// <param name="next">The next middleware in the pipeline.</param>
        /// <returns>A task that completes after the smoke route or remaining pipeline has finished.</returns>
        public async Task InvokeAsync(HttpContext context, RequestDelegate next)
        {
            if (!hostEnvironment.IsDevelopment())
            {
                await next(context);
                return;
            }

            if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path == "/smoke/health")
            {
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync("{\"status\":\"ok\"}");
                return;
            }

            if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path == "/smoke/debug-test")
            {
                try
                {
                    IAzureBlobFileSystem fileSystem = fileSystemProvider.GetFileSystem(AzureBlobFileSystemOptions.MediaFileSystemName);
                    string path = $"/smoke/debug/{Guid.NewGuid():N}.txt";
                    bool existsBefore = fileSystem.FileExists(path);

                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync($"{{\"status\":\"ok\",\"path\":\"{path}\",\"existsBefore\":{existsBefore.ToString().ToLowerInvariant()}}}");
                    return;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "{LogPrefix} Smoke debug test failed.", LogPrefix);
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    await context.Response.WriteAsync("Smoke debug test failed.");
                    return;
                }
            }

            if (HttpMethods.IsPost(context.Request.Method) && context.Request.Path == "/smoke/media-upload")
            {
                IAzureBlobFileSystem? fileSystem = null;
                string? path = null;
                bool fileCreated = false;

                try
                {
                    fileSystem = fileSystemProvider.GetFileSystem(AzureBlobFileSystemOptions.MediaFileSystemName);
                    path = $"/smoke/{Guid.NewGuid():N}.txt";

                    using var payload = new MemoryStream(Encoding.UTF8.GetBytes("smoke-upload"));
                    fileSystem.AddFile(path, payload, true);
                    fileCreated = true;

                    if (!fileSystem.FileExists(path))
                    {
                        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                        await context.Response.WriteAsync("Uploaded file was not found in media storage.");
                        return;
                    }

                    using Stream stream = fileSystem.OpenFile(path);
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    string content = await reader.ReadToEndAsync();

                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync($"{{\"status\":\"ok\",\"exists\":true,\"content\":\"{content}\"}}");
                    return;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "{LogPrefix} Smoke test media upload failed.", LogPrefix);
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    await context.Response.WriteAsync("Smoke test media upload failed.");
                    return;
                }
                finally
                {
                    if (fileCreated && fileSystem is not null && path is not null)
                    {
                        try
                        {
                            fileSystem.DeleteFile(path);
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning(
                                ex,
                                "{LogPrefix} Unable to remove smoke-test media file '{Path}'.",
                                LogPrefix,
                                path);
                        }
                    }
                }
            }

            await next(context);
        }
    }
}

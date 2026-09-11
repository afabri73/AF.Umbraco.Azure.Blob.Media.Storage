using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Media;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Umbraco.StorageProviders.AzureBlob.IO;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Middlewares
{
    /// <summary>
    /// Exposes opt-in diagnostic endpoints for liveness and basic media storage I/O checks.
    /// Active only in the Development environment when registered by the composer with <c>AF_SMOKE_TESTS=1</c>.
    /// </summary>
    public class AzureBlobSmokeTestsMiddleware : IMiddleware
    {
        private const string LogPrefix = "[AFUABMS]";
        private const string SmokeHttpClientName = "AFUABMS-Smoke";
        private const string SmokePngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
        private readonly IAzureBlobFileSystemProvider _fileSystemProvider;
        private readonly IHostEnvironment? _hostEnvironment;
        private readonly IHttpClientFactory? _httpClientFactory;
        private readonly ILogger<AzureBlobSmokeTestsMiddleware> _logger;

        /// <summary>
        /// Initializes the middleware with the original public constructor contract.
        /// Environment and HTTP client services are resolved from the active request when required.
        /// </summary>
        /// <param name="fileSystemProvider">The provider used to resolve the configured media filesystem.</param>
        /// <param name="logger">The structured logger for smoke-test failures and cleanup warnings.</param>
        public AzureBlobSmokeTestsMiddleware(
            IAzureBlobFileSystemProvider fileSystemProvider,
            ILogger<AzureBlobSmokeTestsMiddleware> logger)
        {
            ArgumentNullException.ThrowIfNull(fileSystemProvider);
            ArgumentNullException.ThrowIfNull(logger);

            _fileSystemProvider = fileSystemProvider;
            _logger = logger;
        }

        /// <summary>
        /// Initializes the middleware with services used for environment isolation and loopback ImageSharp requests.
        /// </summary>
        /// <param name="fileSystemProvider">The provider used to resolve the configured media filesystem.</param>
        /// <param name="hostEnvironment">The host environment used to prevent diagnostics from running outside Development.</param>
        /// <param name="httpClientFactory">The factory used for loopback ImageSharp pipeline requests.</param>
        /// <param name="logger">The structured logger for smoke-test failures and cleanup warnings.</param>
        [ActivatorUtilitiesConstructor]
        public AzureBlobSmokeTestsMiddleware(
            IAzureBlobFileSystemProvider fileSystemProvider,
            IHostEnvironment hostEnvironment,
            IHttpClientFactory httpClientFactory,
            ILogger<AzureBlobSmokeTestsMiddleware> logger)
            : this(fileSystemProvider, logger)
        {
            ArgumentNullException.ThrowIfNull(hostEnvironment);
            ArgumentNullException.ThrowIfNull(httpClientFactory);

            _hostEnvironment = hostEnvironment;
            _httpClientFactory = httpClientFactory;
        }

        /// <summary>
        /// Handles smoke endpoints and delegates non-smoke requests to the next middleware.
        /// </summary>
        /// <param name="context">The current HTTP request and response context.</param>
        /// <param name="next">The next middleware in the pipeline.</param>
        /// <returns>A task that completes after the smoke route or remaining pipeline has finished.</returns>
        public async Task InvokeAsync(HttpContext context, RequestDelegate next)
        {
            IHostEnvironment? hostEnvironment = _hostEnvironment ??
                context.RequestServices.GetService<IHostEnvironment>();
            if (hostEnvironment?.IsDevelopment() != true)
            {
                await next(context);
                return;
            }

            if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path == "/smoke/health")
            {
                // The smoke routes run in the pre-pipeline filter, so they answer before Umbraco handles the
                // request and stay reachable even when Umbraco itself failed to boot. Liveness must therefore
                // report the runtime level explicitly: without it, a host whose boot failed - for example on a
                // database belonging to another major - would still answer "ok" while every Umbraco request
                // returns 500.
                IRuntimeState? runtimeState = context.RequestServices.GetService<IRuntimeState>();
                RuntimeLevel runtimeLevel = runtimeState?.Level ?? RuntimeLevel.Unknown;

                context.Response.ContentType = "application/json";

                if (runtimeLevel != RuntimeLevel.Run)
                {
                    _logger.LogError(
                        "{LogPrefix} Smoke liveness reported a non-running Umbraco runtime level '{RuntimeLevel}'.",
                        LogPrefix,
                        runtimeLevel);
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    await context.Response.WriteAsync(
                        $"{{\"status\":\"unavailable\",\"runtimeLevel\":\"{runtimeLevel}\"}}");
                    return;
                }

                await context.Response.WriteAsync($"{{\"status\":\"ok\",\"runtimeLevel\":\"{runtimeLevel}\"}}");
                return;
            }

            if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path == "/smoke/debug-test")
            {
                try
                {
                    IAzureBlobFileSystem fileSystem = _fileSystemProvider.GetFileSystem(AzureBlobFileSystemOptions.MediaFileSystemName);
                    string path = $"/smoke/debug/{Guid.NewGuid():N}.txt";
                    bool existsBefore = fileSystem.FileExists(path);

                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync($"{{\"status\":\"ok\",\"path\":\"{path}\",\"existsBefore\":{existsBefore.ToString().ToLowerInvariant()}}}");
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "{LogPrefix} Smoke debug test failed.", LogPrefix);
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
                    fileSystem = _fileSystemProvider.GetFileSystem(AzureBlobFileSystemOptions.MediaFileSystemName);
                    path = $"/smoke/{Guid.NewGuid():N}.txt";

                    using var initialPayload = new MemoryStream(Encoding.UTF8.GetBytes("smoke-upload"));
                    fileSystem.AddFile(path, initialPayload, true);
                    fileCreated = true;

                    using var overwritePayload = new MemoryStream(Encoding.UTF8.GetBytes("smoke-overwrite"));
                    fileSystem.AddFile(path, overwritePayload, true);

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
                    _logger.LogError(ex, "{LogPrefix} Smoke test media upload failed.", LogPrefix);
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
                            _logger.LogWarning(
                                ex,
                                "{LogPrefix} Unable to remove smoke-test media file '{Path}'.",
                                LogPrefix,
                                path);
                        }
                    }
                }
            }

            if (HttpMethods.IsPost(context.Request.Method) && context.Request.Path == "/smoke/image-transform")
            {
                await RunImageTransformationSmokeAsync(context).ConfigureAwait(false);
                return;
            }

            await next(context);
        }

        private async Task RunImageTransformationSmokeAsync(HttpContext context)
        {
            if (!IsLoopbackHost(context.Request.Host.Host))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsync("Image transformation smoke checks require a loopback host.");
                return;
            }

            IAzureBlobFileSystem? fileSystem = null;
            string? imagePath = null;
            bool fileCreated = false;

            try
            {
                fileSystem = _fileSystemProvider.GetFileSystem(AzureBlobFileSystemOptions.MediaFileSystemName);
                imagePath = $"/smoke/{Guid.NewGuid():N}.png";
                using var payload = new MemoryStream(Convert.FromBase64String(SmokePngBase64));
                fileSystem.AddFile(imagePath, payload, true);
                fileCreated = true;

                Uri mediaUri = BuildLoopbackMediaUri(context, fileSystem.GetUrl(imagePath));
                ImageUrlGenerationOptions[] transformationOptions =
                [
                    new(mediaUri.ToString()) { Width = 1 },
                    new(mediaUri.ToString()) { Height = 1 },
                    new(mediaUri.ToString())
                    {
                        Width = 1,
                        Height = 1,
                        ImageCropMode = ImageCropMode.Crop
                    },
                    new(mediaUri.ToString())
                    {
                        Width = 1,
                        CacheBusterValue = "smoke"
                    }
                ];
                IHttpClientFactory httpClientFactory = _httpClientFactory ??
                    context.RequestServices.GetRequiredService<IHttpClientFactory>();
                HttpClient httpClient = httpClientFactory.CreateClient(SmokeHttpClientName);
                IImageUrlGenerator imageUrlGenerator = context.RequestServices.GetRequiredService<IImageUrlGenerator>();

                foreach (ImageUrlGenerationOptions options in transformationOptions)
                {
                    string generatedImageUrl = imageUrlGenerator.GetImageUrl(options) ??
                        throw new InvalidOperationException("Umbraco did not generate an ImageSharp transformation URL.");
                    Uri requestUri = BuildLoopbackMediaUri(context, generatedImageUrl);
                    using HttpResponseMessage response = await httpClient
                        .GetAsync(requestUri, context.RequestAborted)
                        .ConfigureAwait(false);
                    byte[] content = await response.Content
                        .ReadAsByteArrayAsync(context.RequestAborted)
                        .ConfigureAwait(false);

                    if (response.StatusCode != HttpStatusCode.OK ||
                        response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true ||
                        content.Length == 0)
                    {
                        throw new InvalidOperationException(
                            $"Image transformation request returned status {(int)response.StatusCode} or invalid image content.");
                    }
                }

                string missingPath = $"/smoke/missing-{Guid.NewGuid():N}.png";
                Uri missingUri = BuildLoopbackMediaUri(context, fileSystem.GetUrl(missingPath));
                using HttpResponseMessage missingResponse = await httpClient
                    .GetAsync(missingUri, context.RequestAborted)
                    .ConfigureAwait(false);
                if (missingResponse.StatusCode != HttpStatusCode.NotFound)
                {
                    throw new InvalidOperationException(
                        $"Missing media returned status {(int)missingResponse.StatusCode} instead of 404.");
                }

                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(
                    "{\"status\":\"ok\",\"transformations\":4,\"missingStatus\":404}",
                    context.RequestAborted);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "{LogPrefix} Image transformation smoke test failed.", LogPrefix);
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsync("Image transformation smoke test failed.");
            }
            finally
            {
                if (fileCreated && fileSystem is not null && imagePath is not null)
                {
                    try
                    {
                        fileSystem.DeleteFile(imagePath);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(
                            ex,
                            "{LogPrefix} Unable to remove smoke-test image '{Path}'.",
                            LogPrefix,
                            imagePath);
                    }
                }
            }
        }

        private static Uri BuildLoopbackMediaUri(HttpContext context, string mediaUrl)
        {
            Uri baseUri = new($"{context.Request.Scheme}://{context.Request.Host.Value}");
            string localPath = Uri.TryCreate(mediaUrl, UriKind.Absolute, out Uri? absoluteMediaUri)
                ? absoluteMediaUri.PathAndQuery
                : mediaUrl.TrimStart('~');
            return new Uri(baseUri, localPath);
        }

        private static bool IsLoopbackHost(string host)
        {
            if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return IPAddress.TryParse(host, out IPAddress? address) && IPAddress.IsLoopback(address);
        }
    }
}

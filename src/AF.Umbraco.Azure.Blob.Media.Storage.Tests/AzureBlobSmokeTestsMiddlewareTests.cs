using System.Text;
using AF.Umbraco.Azure.Blob.Media.Storage.Middlewares;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Umbraco.StorageProviders.AzureBlob.IO;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Tests;

/// <summary>
/// Verifies the environment boundary for diagnostic HTTP endpoints.
/// </summary>
public sealed class AzureBlobSmokeTestsMiddlewareTests
{
    /// <summary>
    /// Verifies that smoke routes remain unavailable outside the Development environment.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_ProductionEnvironment_DelegatesToNextMiddleware()
    {
        var middleware = new AzureBlobSmokeTestsMiddleware(
            new GuardAzureBlobFileSystemProvider(),
            new TestHostEnvironment(Environments.Production),
            NullLogger<AzureBlobSmokeTestsMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Path = "/smoke/health";
        bool nextInvoked = false;

        await middleware.InvokeAsync(context, _ =>
        {
            nextInvoked = true;
            return Task.CompletedTask;
        });

        Assert.True(nextInvoked);
    }

    /// <summary>
    /// Verifies that the liveness endpoint is available in Development without accessing storage.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_DevelopmentHealthRequest_ReturnsOkPayload()
    {
        var middleware = new AzureBlobSmokeTestsMiddleware(
            new GuardAzureBlobFileSystemProvider(),
            new TestHostEnvironment(Environments.Development),
            NullLogger<AzureBlobSmokeTestsMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/smoke/health";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, _ => Task.CompletedTask);

        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        string responseBody = await reader.ReadToEndAsync();

        Assert.Equal("application/json", context.Response.ContentType);
        Assert.Equal("{\"status\":\"ok\"}", responseBody);
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;

        public string ApplicationName { get; set; } = nameof(AzureBlobSmokeTestsMiddlewareTests);

        public string ContentRootPath { get; set; } = string.Empty;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class GuardAzureBlobFileSystemProvider : IAzureBlobFileSystemProvider
    {
        public IAzureBlobFileSystem GetFileSystem(string name) =>
            throw new InvalidOperationException($"Storage access was not expected for '{name}'.");
    }
}

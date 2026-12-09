using AF.Umbraco.Azure.Blob.Media.Storage.Composers;
using Azure.Storage.Blobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SixLabors.ImageSharp.Web.Caching;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Core.Logging;
using Umbraco.Cms.Imaging.ImageSharp;
using Umbraco.StorageProviders.AzureBlob.ImageSharp;
using Umbraco.StorageProviders.AzureBlob.IO;

namespace AF.Umbraco.Azure.Blob.Media.Storage.Tests;

/// <summary>
/// Verifies version-sensitive package composition metadata.
/// </summary>
public sealed class AzureBlobComposerTests
{
    /// <summary>
    /// Verifies that Azure Blob registrations run after Umbraco has registered its ImageSharp services.
    /// </summary>
    [Fact]
    public void Composer_RunsAfterUmbracoImageSharpComposer()
    {
        ComposeAfterAttribute attribute = Assert.Single(
            typeof(AzureBlobComposer)
                .GetCustomAttributes(typeof(ComposeAfterAttribute), inherit: false)
                .Cast<ComposeAfterAttribute>());

        Assert.Equal(typeof(ImageSharpComposer), attribute.RequiredType);
    }

    /// <summary>
    /// Verifies that package composition resolves the Azure Blob implementation for <see cref="IImageCache"/>.
    /// </summary>
    [Fact]
    public void Compose_RegistersAzureBlobFileSystemImageCache()
    {
        Dictionary<string, string?> settings = new()
        {
            ["Umbraco:Storage:AzureBlob:Media:ConnectionString"] = "https://account.blob.core.windows.net",
            ["Umbraco:Storage:AzureBlob:Media:ContainerName"] = "media",
            ["Umbraco:Storage:AzureBlob:Media:VirtualPath"] = "~/media",
            ["Umbraco:Storage:AzureBlob:ImageSharp:ConnectionString"] = "https://account.blob.core.windows.net",
            ["Umbraco:Storage:AzureBlob:ImageSharp:ContainerName"] = "cache",
            ["Umbraco:Storage:AzureBlob:ImageSharp:ContainerRootPath"] = "cache",
            ["Umbraco:Storage:AzureBlob:ImageSharp:VirtualPath"] = "~/media"
        };
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
        ServiceCollection services = new();
        services.AddSingleton(configuration);
        TestUmbracoBuilder builder = new(services, configuration);
        new AzureBlobComposer().Compose(builder);
        services.PostConfigure<AzureBlobFileSystemOptions>("ImageSharp", options =>
            options.TryCreateBlobContainerClientUsingUri(uri => new BlobContainerClient(uri)));

        using ServiceProvider serviceProvider = services.BuildServiceProvider();
        IImageCache imageCache = serviceProvider.GetRequiredService<IImageCache>();

        Assert.IsType<AzureBlobFileSystemImageCache>(imageCache);
    }

    private sealed class TestUmbracoBuilder(
        IServiceCollection services,
        IConfiguration configuration) : IUmbracoBuilder
    {
        public IServiceCollection Services { get; } = services;

        public IConfiguration Config { get; } = configuration;

        public TypeLoader TypeLoader => null!;

        public ILoggerFactory BuilderLoggerFactory => NullLoggerFactory.Instance;

        // IUmbracoBuilder still declares this obsolete member on the supported majors, so the test double must implement it.
#pragma warning disable CS0618
        public global::Umbraco.Cms.Core.Hosting.IHostingEnvironment? BuilderHostingEnvironment => null;
#pragma warning restore CS0618

        public IProfiler Profiler => null!;

        public AppCaches AppCaches => AppCaches.Disabled;

        public TBuilder WithCollectionBuilder<TBuilder>()
            where TBuilder : ICollectionBuilder =>
            throw new NotSupportedException("Collection builders are not required by this composition test.");

        public void Build()
        {
        }
    }
}

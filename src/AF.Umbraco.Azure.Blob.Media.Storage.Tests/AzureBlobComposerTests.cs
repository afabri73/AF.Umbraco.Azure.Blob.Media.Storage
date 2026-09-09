using AF.Umbraco.Azure.Blob.Media.Storage.Composers;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Imaging.ImageSharp;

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
}

using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Web.Common.ApplicationBuilder;

namespace AF.Umbraco.Azure.Blob.Media.Storage.SmokeTests
{
    /// <summary>
    /// Registers the opt-in smoke endpoints on the compatibility hosts.
    /// Umbraco discovers this composer by assembly scan, so a host only needs to reference this project.
    /// </summary>
    public class AzureBlobSmokeTestsComposer : IComposer
    {
        /// <summary>
        /// Registers the smoke middleware and its pre-pipeline filter when <c>AF_SMOKE_TESTS=1</c> is set.
        /// The filter runs before Umbraco handles the request, so the smoke routes stay reachable even
        /// when Umbraco itself failed to boot; the liveness route reports the runtime level accordingly.
        /// </summary>
        /// <param name="builder">The Umbraco builder.</param>
        public void Compose(IUmbracoBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);

            if (Environment.GetEnvironmentVariable("AF_SMOKE_TESTS") != "1")
            {
                return;
            }

            builder.Services.AddHttpClient("AFUABMS-Smoke");
            builder.Services.TryAddTransient<AzureBlobSmokeTestsMiddleware>();
            builder.Services.Configure<UmbracoPipelineOptions>(options =>
            {
                options.AddFilter(new UmbracoPipelineFilter("AzureBlobSmokeTests")
                {
                    PrePipeline = app => app.UseMiddleware<AzureBlobSmokeTestsMiddleware>()
                });
            });
        }
    }
}

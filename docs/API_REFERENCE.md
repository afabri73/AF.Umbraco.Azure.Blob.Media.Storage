# API Reference

## Public Composition Entry Point

### `AF.Umbraco.Azure.Blob.Media.Storage.Composers.AzureBlobComposer`

Registers all runtime behaviors of the package.

Main registrations:

- `AddAzureBlobMediaFileSystem()`
- `AddAzureBlobFileSystem("ImageSharp")`
- named ImageSharp filesystem options normalized to the configured `ContainerRootPath`, with `cache` as the default
- `AddAzureBlobImageSharpCache("ImageSharp")`
- `AzureBlobStartupConnectivityHostedService`
- `AzureBlobCacheRetentionCleanupHostedService`
- internal `AzureBlobRetentionLeaseCoordinator`

The composer registers no pipeline filter, and `AzureBlobComposer` is the only public type in the
package.

## Hosted Service

### `AF.Umbraco.Azure.Blob.Media.Storage.Bootstrap.AzureBlobStartupConnectivityHostedService`

Fail-fast startup checker.

Responsibilities:

- requires sections:
  - `Umbraco:Storage:AzureBlob:Media`
  - `Umbraco:Storage:AzureBlob:ImageSharp`
- requires keys per section:
  - `ConnectionString`
  - `ContainerName`
- reads the optional startup mode from `AFUABMS:Startup:Mode`
- creates each client from the corresponding named provider options
- supports `CreateIfMissing` (default) and `ValidateOnly` startup modes
- creates missing containers only in `CreateIfMissing` mode
- propagates authorization failures without converting them to missing-container results
- fails startup when requirements are not met

Log prefix: `[AFUABMS]`

### `AF.Umbraco.Azure.Blob.Media.Storage.Bootstrap.AzureBlobCacheRetentionCleanupHostedService`

Background cleanup service for ImageSharp cache retention.

Responsibilities:

- reads `Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention`
- applies normal mode retention (`Enabled`, `NumberOfDays`) with the age clamped to `1`-`36500` days
- applies test mode retention (`TestModeEnable`, `TestModeSweepSeconds`, `TestModeMaxAgeMinutes`)
- validates the retention section at startup and blocks startup when a value cannot be converted to its type
- pauses cleanup with a warning, instead of stopping the host, when an invalid value is loaded at runtime
- bounds each sweep through `MaxBlobsPerSweep` and resumes the next sweep from the listing position stored on the coordination blob
- applies the configurable sweep interval, backlog delay, configuration-check intervals, retry delay, and lease timing (`SweepIntervalHours`, `BacklogSweepDelaySeconds`, `DisabledCheckIntervalSeconds`, `ScheduleCheckIntervalSeconds`, `RetryDelaySeconds`, `LeaseDurationSeconds`, `LeaseRenewalIntervalSeconds`)
- applies randomized scheduling through `SweepJitterSeconds`
- deletes expired cache blobs only under the effective ImageSharp `ContainerRootPath`
- creates the client from the named provider options so configured client factories and retry policies are preserved
- coordinates instances through a renewable lease blob, cancels the active sweep when renewal fails, and isolates individual deletion failures
- logs a warning with scanned, deleted, failed, limit-reached, resumed, and duration metrics only when at least one deletion fails; successful sweeps and lease contention are not logged

Log prefix: `[AFUABMS]`

### `AF.Umbraco.Azure.Blob.Media.Storage.SmokeTests.AzureBlobSmokeTestsMiddleware`

**Not published.** This type lives in the repository-only `AF.Umbraco.Azure.Blob.Media.Storage.SmokeTests`
project, referenced by the compatibility hosts and never packed. Its composer registers it, and its
pre-pipeline filter `AzureBlobSmokeTests`, only when `AF_SMOKE_TESTS=1`; the routes are served only in
the Development environment. It is documented here because the smoke procedure relies on it, not
because it is part of the package API.

Public constructors:

- `(IAzureBlobFileSystemProvider, ILogger<AzureBlobSmokeTestsMiddleware>)` remains available for binary compatibility and resolves newer request-scoped dependencies from `HttpContext.RequestServices`
- `(IAzureBlobFileSystemProvider, IHostEnvironment, IHttpClientFactory, ILogger<AzureBlobSmokeTestsMiddleware>)` is the constructor selected by dependency injection

Endpoints:

- `GET /smoke/health`
  - returns `{ "status": "ok" }`
- `GET /smoke/debug-test`
  - verifies filesystem reachability (`FileExists` on generated path)
- `POST /smoke/media-upload`
  - writes, overwrites, checks, reads, and removes a temporary text file in media storage
- `POST /smoke/image-transform`
  - uploads a temporary PNG and generates `width`, `height`, `mode=crop`, and `v` requests through Umbraco's registered `IImageUrlGenerator`, preserving HMAC authorization when configured
  - performs the generated ImageSharp requests through the loopback host
  - requires a loopback request host, verifies missing media returns `404`, and removes the original PNG

Non-smoke paths and every request outside Development continue through the remaining middleware pipeline.

## Error Behavior

- missing required configuration produces `InvalidOperationException` and blocks startup
- malformed endpoints or connection strings produce `FormatException` and block startup
- Azure service or authorization failures propagate as `RequestFailedException`
- retention setup failures are logged as warnings and retried without terminating the host
- individual retention deletion failures are logged and do not abort the remaining sweep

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
- optional `AzureBlobSmokeTestsMiddleware` when `AF_SMOKE_TESTS=1`

Pipeline filters:

- `AzureBlobSmokeTests` (only when `AF_SMOKE_TESTS=1`)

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
- checks connectivity with `BlobServiceClient.GetPropertiesAsync`
- ensures containers exist with `BlobContainerClient.CreateIfNotExistsAsync`
- fails startup when requirements are not met

Log prefix: `[AFUABMS]`

### `AF.Umbraco.Azure.Blob.Media.Storage.Bootstrap.AzureBlobCacheRetentionCleanupHostedService`

Background cleanup service for ImageSharp cache retention.

Responsibilities:

- reads `Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention`
- applies normal mode retention (`Enabled`, `NumberOfDays`)
- applies test mode retention (`TestModeEnable`, `TestModeSweepSeconds`, `TestModeMaxAgeMinutes`)
- deletes expired cache blobs only under the effective ImageSharp `ContainerRootPath`
- creates the client from the named provider options so configured client factories and retry policies are preserved

Log prefix: `[AFUABMS]`

### `AF.Umbraco.Azure.Blob.Media.Storage.Middlewares.AzureBlobSmokeTestsMiddleware`

Registered only when `AF_SMOKE_TESTS=1` and serves routes only in the Development environment.

Endpoints:

- `GET /smoke/health`
  - returns `{ "status": "ok" }`
- `GET /smoke/debug-test`
  - verifies filesystem reachability (`FileExists` on generated path)
- `POST /smoke/media-upload`
  - writes, checks, reads, and removes a temporary text file in media storage

Non-smoke paths and every request outside Development continue through the remaining middleware pipeline.

## Error Behavior

- missing required configuration produces `InvalidOperationException` and blocks startup
- malformed connection strings produce `FormatException` and block startup
- Azure service or authorization failures propagate as `RequestFailedException`
- retention failures are logged as warnings and retried without terminating the host

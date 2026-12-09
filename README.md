# AF.Umbraco.Azure.Blob.Media.Storage

Azure Blob media storage for Umbraco 15-18 on .NET 9 and .NET 10 (Umbraco 17 and 18 require .NET 10).

This package configures Umbraco to use Azure Blob for:

- Media filesystem
- ImageSharp cache
- Startup fail-fast checks using the provider-configured Azure clients
- Bounded, multi-instance-safe ImageSharp cache-retention cleanup

**No `Program.cs` changes are required.**

## Compatibility

- Umbraco CMS: `15.x`, `16.x`, `17.x`, `18.x`
- .NET: `9.0`, `10.0` (Umbraco 17.x and 18.x require `10.0`)

## Dependencies

- `Umbraco.StorageProviders.AzureBlob`
- `Umbraco.StorageProviders.AzureBlob.ImageSharp`

## Current Release

`2.1.0` is a backward-compatible feature release across Umbraco `15.x`-`18.x`. Existing configurations need no change:

- The cache-retention sweep interval, backlog delay, retry delay, and coordination-lease timing are configurable in `Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention`. Every key is optional, keeps the previous fixed value as its default, and is clamped to documented bounds.
- Bounded cache-retention sweeps resume from the listing position where the previous sweep stopped, so caches larger than `MaxBlobsPerSweep` are fully covered and a backlog is drained in bounded batches.
- Malformed cache-retention values block startup with a critical log, and an invalid value loaded at runtime pauses cleanup with a warning instead of stopping the host.
- Cache-retention logging is limited to anomalies, and the unused localization resources are no longer shipped in the package.
- The Umbraco 17 and 18 compatibility hosts run Umbraco CMS 17.8.3 and 18.3.2.

The complete list of changes is in the [Changelog](docs/CHANGELOG.md#210---2026-12-09).

## Previous Releases

`2.0.0` shipped runtime code only. The public type `AzureBlobSmokeTestsMiddleware` was no longer published, leaving `AzureBlobComposer` as the only public type, and the redundant `Umbraco.Cms.Web.Common` dependency was removed; see [Upgrading from 1.0.0](#upgrading-from-100) and the [Changelog](docs/CHANGELOG.md#200---2026-09-11).

`1.0.0` is the first public release. It introduced composer-based registration on top of the official Umbraco Azure Blob providers, startup fail-fast validation of both containers, configurable ImageSharp cache-retention cleanup, and the opt-in smoke endpoints.

## Unreleased Changes

Changes merged after `2.1.0` and not yet published are listed under [Unreleased](docs/CHANGELOG.md#unreleased) in the changelog.

## Compatibility Hosts and Local Smoke Checks

- Local compatibility hosts are included under `src/Umbraco.Cms.15.x`, `src/Umbraco.Cms.16.x`, `src/Umbraco.Cms.17.x`, and `src/Umbraco.Cms.18.x`.
- Each host supports local overrides through `appsettings.Local.json`.
- VS Code Run and Debug configurations and their build tasks are available for every compatibility host.
- The `All hosts` VS Code compound starts every Kestrel host in one action, each with its own debug session. See [Development](docs/DEVELOPMENT.md) for prerequisites and verification steps.
- Automated unit tests target both .NET 9 and .NET 10.

| Host | HTTP | HTTPS |
|---|---|---|
| Umbraco 15 | `http://localhost:5015` | `https://localhost:44375` |
| Umbraco 16 | `http://localhost:5016` | `https://localhost:44376` |
| Umbraco 17 | `http://localhost:5017` | `https://localhost:44377` |
| Umbraco 18 | `http://localhost:5018` | `https://localhost:44378` |

Umbraco 18 uses `Umbraco:CMS:Imaging:HMACSecretKey`. The tracked `appsettings.json` contains an empty placeholder; set the real value only in the git-ignored `appsettings.Local.json`.

## Installation

```bash
dotnet add package AF.Umbraco.Azure.Blob.Media.Storage --version 2.1.0
```

### Upgrading from 1.0.0

`2.0.0` is a major release because the public type `AzureBlobSmokeTestsMiddleware` is no longer
published: diagnostic smoke support moved out of the package and `AzureBlobComposer` is now its only
public type.

Installations that rely on auto-composition - the documented and expected usage - need no change: the
composer, configuration keys, startup modes, and retention behaviour are unchanged. Only a host that
referenced the smoke middleware directly in its own code will fail to compile; that host must drop the
reference, since the middleware now lives in a repository-only project that is not distributed.

## Build and Test

```bash
dotnet restore src/AF.Umbraco.Azure.Blob.Media.Storage.sln
dotnet build src/AF.Umbraco.Azure.Blob.Media.Storage.sln -c Release --no-restore --maxcpucount:1 /p:GeneratePackageOnBuild=false
dotnet test src/AF.Umbraco.Azure.Blob.Media.Storage.Tests/AF.Umbraco.Azure.Blob.Media.Storage.Tests.csproj -c Release --no-build --no-restore
dotnet format src/AF.Umbraco.Azure.Blob.Media.Storage.sln --verify-no-changes --no-restore
```

Set `AFUABMS_AZURITE_CONNECTION_STRING` and run the `Category=Azurite` test filter to execute the storage-backed lease-contention and lease-loss regressions. See [Testing](docs/TESTING.md) for the command and safety notes.

Each Umbraco compatibility host must use a dedicated smoke-test database. The smoke script disables unattended upgrades, so a database created by another Umbraco major makes the run fail at startup instead of being migrated in place. Do not reuse a database across Umbraco 15, 16, 17, and 18. See [Testing](docs/TESTING.md#storage-backed-smoke-checks) for the recommended names and per-host commands.

Generate a local NuGet package only when release metadata is ready:

```bash
dotnet pack src/AF.Umbraco.Azure.Blob.Media.Storage/AF.Umbraco.Azure.Blob.Media.Storage.csproj -c Release --no-build
```

## Required Configuration

Required sections:

- `Umbraco:Storage:AzureBlob:Media`
- `Umbraco:Storage:AzureBlob:ImageSharp`

Required keys in both sections:

- `ConnectionString`
- `ContainerName`

The named `ImageSharp` filesystem additionally requires:

- `VirtualPath`

If a required section/key is missing, startup is blocked.

## Optional Configuration

The following key is optional in both the `Media` and `ImageSharp` sections:

- `ContainerRootPath`

The following key is optional only in the `Media` section; it is required by the official JSON schema for the named `ImageSharp` filesystem:

- `VirtualPath`

The `Startup` and `ImageSharp:CacheRetention` sections are also optional. The package applies the documented defaults when these sections or individual keys are omitted.

## Startup Validation

Configuration path:

- `AFUABMS:Startup:Mode`

The `Startup` section and its `Mode` key are optional. When omitted, `Mode` defaults to `CreateIfMissing`.

Supported modes:

- `CreateIfMissing` (default): verifies access and creates either container when absent.
- `ValidateOnly`: verifies that both containers already exist and never attempts creation.

Startup validation uses the same named `BlobContainerClient` factories as the media and ImageSharp providers. Custom credentials, endpoints, client options, and retry policies therefore apply consistently to startup and runtime operations. Azure `401`/`403` failures remain visible as authorization errors and block startup.

## Cache Retention Cleanup

Configuration path:

- `Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention`

The `CacheRetention` section and every key below are optional. Omitting the entire section keeps cleanup disabled.

| Key | Required | Default | Notes |
| --- | --- | --- | --- |
| `Enabled` | No | `false` | Enables normal retention cleanup. |
| `NumberOfDays` | No | `90` | Maximum cache age in normal mode. Clamped to `1`-`36500` days. |
| `MaxBlobsPerSweep` | No | `10000` | Clamped to `1`-`1000000`. |
| `SweepJitterSeconds` | No | `300` | Clamped to `0`-`3600`. |
| `SweepIntervalHours` | No | `12` | Interval between complete sweeps in normal mode. Clamped to `1`-`8760` hours. |
| `BacklogSweepDelaySeconds` | No | `300` | Delay before resuming a sweep that stopped at `MaxBlobsPerSweep`. Clamped to `5`-`86400`. |
| `DisabledCheckIntervalSeconds` | No | `300` | How often the configuration is read again while cleanup is disabled. Clamped to `5`-`86400`. |
| `ScheduleCheckIntervalSeconds` | No | `60` | Longest wait between configuration checks while a sweep is scheduled. Clamped to `1`-`3600`. |
| `RetryDelaySeconds` | No | `60` | Delay before a new attempt after a failed or skipped sweep. Clamped to `5`-`3600`. |
| `LeaseDurationSeconds` | No | `60` | Duration of the coordination lease. Clamped to the Azure limits `15`-`60`. |
| `LeaseRenewalIntervalSeconds` | No | `30` | Lease renewal interval. Clamped to `5` and at most `LeaseDurationSeconds` minus `5`. |
| `TestModeEnable` | No | `false` | Enables the test-mode schedule and maximum age. |
| `TestModeSweepSeconds` | No | `30` | Minimum effective value: `5`. |
| `TestModeMaxAgeMinutes` | No | `10` | Minimum effective value: `1`. |

Behavior:

- normal mode: deletes cache blobs older than `NumberOfDays` every `SweepIntervalHours` (12 hours by default), plus randomized jitter
- test mode: sweep/max-age controlled by `TestModeSweepSeconds` / `TestModeMaxAgeMinutes`

Only one application instance sweeps a cache root at a time. Instances coordinate through the renewable `cache/.af-cache-retention.lock` blob, and the active sweep stops if lease renewal fails. Each sweep is bounded by `MaxBlobsPerSweep`. A sweep with deletion failures logs a warning with scanned, deleted, failed, limit, resumed, and duration values; a successful sweep emits no log entry. When a sweep reaches `MaxBlobsPerSweep`, it stores its listing position on the coordination blob, and the next sweep, on any instance, resumes from there after `BacklogSweepDelaySeconds` (five minutes by default) instead of starting again from the beginning. Large caches are therefore covered in bounded batches.

A value that cannot be converted to its type, such as `"NumberOfDays": "ninety"`, blocks application startup. When such a value is introduced while the application runs, cleanup pauses with a warning and resumes after the configuration is corrected.

## Storage Layout

Recommended setup: separate containers.

- `Media.ContainerName = umbraco17-media`
- `ImageSharp.ContainerName = umbraco17-cache`

Shared-container setup is supported, but use explicit root isolation:

- `Media.ContainerRootPath = media`
- `ImageSharp.ContainerRootPath = cache`

Without explicit isolation, media and cache paths can overlap.

The ImageSharp `ContainerRootPath` is the complete cache prefix. When it is omitted or blank, the package uses `cache`. The retention service uses the same resolved prefix and never scans fallback prefixes outside that root.

## Configuration Example

```json
{
  "AFUABMS": {
    "Startup": {
      "Mode": "CreateIfMissing"
    }
  },
  "Umbraco": {
    "Storage": {
      "AzureBlob": {
        "Media": {
          "ConnectionString": "DefaultEndpointsProtocol=http;AccountName=azurite-storage;AccountKey=...;BlobEndpoint=http://127.0.0.1:10000/azurite-storage;",
          "ContainerName": "umbraco17",
          "ContainerRootPath": "media",
          "VirtualPath": "~/media"
        },
        "ImageSharp": {
          "ConnectionString": "DefaultEndpointsProtocol=http;AccountName=azurite-storage;AccountKey=...;BlobEndpoint=http://127.0.0.1:10000/azurite-storage;",
          "ContainerName": "umbraco17",
          "ContainerRootPath": "cache",
          "VirtualPath": "~/media",
          "CacheRetention": {
            "Enabled": false,
            "NumberOfDays": 90,
            "MaxBlobsPerSweep": 10000,
            "SweepJitterSeconds": 300,
            "SweepIntervalHours": 12,
            "BacklogSweepDelaySeconds": 300,
            "DisabledCheckIntervalSeconds": 300,
            "ScheduleCheckIntervalSeconds": 60,
            "RetryDelaySeconds": 60,
            "LeaseDurationSeconds": 60,
            "LeaseRenewalIntervalSeconds": 30,
            "TestModeEnable": false,
            "TestModeSweepSeconds": 30,
            "TestModeMaxAgeMinutes": 10
          }
        }
      }
    }
  }
}
```

## Managed Identity

> **Verification status.** Managed Identity support is covered by unit tests and by the startup
> validation paths, but the opt-in end-to-end verification against a live Azure Storage account with
> RBAC has not been run for this release. Validate it in your own environment before relying on
> passwordless authentication in production. The procedure is documented in [Testing](docs/TESTING.md).

For passwordless Azure deployments, add the `Azure.Identity` package to the Umbraco host, set each `ConnectionString` value to the Blob service URI, for example `https://myaccount.blob.core.windows.net`, and configure the official provider client factory with an Azure Identity credential:

```csharp
using Azure.Identity;
using Azure.Storage.Blobs;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.StorageProviders.AzureBlob.IO;

builder.Services.PostConfigure<AzureBlobFileSystemOptions>("Media", options =>
    options.TryCreateBlobContainerClientUsingUri(uri =>
        new BlobContainerClient(uri, new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned))));

builder.Services.PostConfigure<AzureBlobFileSystemOptions>("ImageSharp", options =>
    options.TryCreateBlobContainerClientUsingUri(uri =>
        new BlobContainerClient(uri, new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned))));
```

Use `DefaultAzureCredential` for local passwordless development when appropriate, and prefer an explicit `ManagedIdentityCredential` in Azure production environments. For a user-assigned identity, use `ManagedIdentityId.FromUserAssignedClientId(clientId)`. Pre-provision containers, grant `Storage Blob Data Contributor` at the narrowest practical scope, and select `ValidateOnly` when the application identity must not create containers. The opt-in live verification procedure is documented in [Testing](docs/TESTING.md). See the [Azure SDK authentication guidance](https://learn.microsoft.com/en-us/dotnet/azure/sdk/authentication/best-practices).

## Smoke Endpoints (Opt-In)

Smoke endpoints are **not part of the published package**. They live in the repository-only
`AF.Umbraco.Azure.Blob.Media.Storage.SmokeTests` project, which the compatibility hosts reference to
verify the package through its public API. A consumer installing the NuGet package never receives
them. Running them from a clone requires both the Development environment and the explicit feature
flag:

```bash
ASPNETCORE_ENVIRONMENT=Development
AF_SMOKE_TESTS=1
```

Endpoints:

- `GET /smoke/health` - reports the Umbraco runtime level; `503` unless it reached `Run`
- `GET /smoke/debug-test`
- `POST /smoke/media-upload`
- `POST /smoke/image-transform`

The media check validates upload, overwrite, read-back, and delete. The image check uploads a temporary PNG, generates HMAC-aware `width`, `height`, `mode=crop`, and `v` query variants through Umbraco's image URL generator, exercises them through the local ImageSharp pipeline, verifies that missing media returns `404`, and deletes the original PNG. Generated ImageSharp cache entries remain subject to the configured retention policy. Never enable diagnostic routes in staging or production.

## Security

- Keep connection strings, HMAC keys, database credentials, and unattended-install passwords in environment variables, user secrets, or git-ignored `appsettings.Local.json` files.
- Grant only the Azure Storage permissions required by the selected startup mode, media/cache operations, and optional retention cleanup and lease coordination.
- Keep `AF_SMOKE_TESTS` disabled outside local or isolated CI environments.
- Review dependency advisories before publishing each release.

## Documentation

- [Documentation index](docs/README.md)
- [API reference](docs/API_REFERENCE.md)
- [Architecture](docs/ARCHITECTURE.md)
- [Changelog](docs/CHANGELOG.md)
- [Configuration](docs/CONFIGURATION.md)
- [Development](docs/DEVELOPMENT.md)
- [Maintenance](docs/MAINTENANCE.md)
- [Project structure](docs/PROJECT_STRUCTURE.md)
- [Testing](docs/TESTING.md)
- [Security](docs/SECURITY.md)
- [Dependency audit](docs/DEPENDENCY_AUDIT.md)
- [Technical manual](docs/manuals/TECHNICAL_MANUAL.md)
- [User guide](docs/manuals/USER_GUIDE.md)

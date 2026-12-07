# Architecture

## Overview

This package integrates Azure Blob storage into Umbraco media and ImageSharp cache pipelines using official Umbraco Azure Blob providers.

Design goals:

- zero host `Program.cs` changes
- deterministic startup checks (fail-fast)
- explicit and predictable media/cache storage behavior

Compatibility validation hosts:

- `src/Umbraco.Cms.15.x` (`net9.0`, `net10.0`)
- `src/Umbraco.Cms.16.x` (`net9.0`, `net10.0`)
- `src/Umbraco.Cms.17.x` (`net10.0`)
- `src/Umbraco.Cms.18.x` (`net10.0`)

## High-Level Components

- `AzureBlobComposer`
  - central composition entry point
- `AzureBlobStartupConnectivityHostedService`
  - startup config and container access checks through provider-configured clients
- `AzureBlobCacheRetentionCleanupHostedService`
  - bounded scheduled retention cleanup for ImageSharp cache blobs
- `AzureBlobRetentionLeaseCoordinator`
  - renewable Azure Blob lease for multi-instance cleanup coordination
  - lease-loss cancellation signal that stops the active retention sweep
- `AzureBlobSmokeTestsMiddleware` (opt-in)
  - diagnostics endpoints for local and CI

## Registration Model

Package registration is composer-driven (`IComposer`) and runs after ImageSharp composition.

Pipeline filters use the single-argument `UmbracoPipelineFilter` constructor and assign `PrePipeline` through an object initializer. This avoids the constructor-signature difference introduced by Umbraco 18 while preserving compatibility with Umbraco 15-17.

At compose time:

1. media filesystem is mapped to Azure Blob (`Media` section)
2. named Azure Blob filesystem `ImageSharp` is registered
3. the named ImageSharp root is normalized, defaulting to `cache`
4. ImageSharp cache is bound to the named filesystem without overriding its configured root
5. the retention lease coordinator and hosted services are registered

## Startup Flow

1. Read `Media` and `ImageSharp` Azure Blob sections.
2. Check required keys (`ConnectionString`, `ContainerName`).
3. Resolve both `BlobContainerClient` instances from the named provider options.
4. Read and apply the optional `AFUABMS:Startup:Mode` setting.
   - `CreateIfMissing`: create either container when absent.
   - `ValidateOnly`: require both pre-provisioned containers without creating them.
5. Continue boot only on success.

The same client factories serve startup, filesystem, cache, and retention operations. Custom credentials, endpoints, transports, and retry policies therefore remain consistent across the package.

## Storage Layout Behavior

Recommended topology:

- separate containers (`<host>-media`, `<host>-cache`)

Supported topology:

- shared container with explicit prefixes:
  - media: `ContainerRootPath = media`
  - cache: `ContainerRootPath = cache`

The effective ImageSharp root is resolved once from the named filesystem options. An empty root becomes `cache`; an explicit root is normalized and preserved. The retention service reads the same options and enumerates only that effective prefix.

Retention uses `<effective-cache-prefix>/.af-cache-retention.lock` as a renewable lease blob, held for `LeaseDurationSeconds` and renewed every `LeaseRenewalIntervalSeconds`. A competing instance skips its sweep when it cannot acquire the lease. A renewal failure cancels the owner sweep because exclusive ownership can no longer be guaranteed. Enumeration is capped by `MaxBlobsPerSweep`; when the cap stops a sweep, its continuation token is stored as metadata on the lease blob under the active lease, and the next sweep resumes from it after `BacklogSweepDelaySeconds`, so every cache blob is eventually examined. Schedules include configurable jitter. A sweep with deletion failures emits a structured warning that exposes scanned, deleted, failed, limit-reached, resumed, and duration values; successful sweeps and lease contention are not logged, so the package stays silent during normal operation.

## Error Handling Model

### Startup

- invalid configuration or connectivity error blocks startup
- logs are emitted with prefix `[AFUABMS]`

## Diagnostics Model

Diagnostics are not part of the published package. The `AF.Umbraco.Azure.Blob.Media.Storage.SmokeTests`
project, referenced only by the compatibility hosts and never packed, carries its own composer and
middleware and reaches the package exclusively through its public API. When `AF_SMOKE_TESTS=1` and the
host environment is Development, that middleware exposes:

- liveness route (`/smoke/health`), which reports the Umbraco runtime level and answers `503` unless it reached `Run`
- storage reachability route (`/smoke/debug-test`)
- storage write/read route (`/smoke/media-upload`)
- ImageSharp transformation and missing-media route (`/smoke/image-transform`)

These routes are disabled by default.

The filter runs before Umbraco handles the request, so the routes stay reachable when Umbraco itself
failed to boot; this is why liveness reports the runtime level instead of an unconditional `ok`.

The media route deletes its temporary test blob after overwrite/read-back checks. The image route uses Umbraco's registered `IImageUrlGenerator` so configured HMAC authorization is preserved, then deletes its temporary original after loopback transformation and missing-media checks; generated cache entries follow normal retention. Requests outside Development are delegated to the remaining pipeline even if the feature flag is set.

## Test Boundaries

The automated test project targets .NET 9 and .NET 10. It protects:

- composer ordering relative to Umbraco ImageSharp
- cache-root normalization and listing-prefix isolation
- Development-only exposure of smoke endpoints
- startup modes, provider-client reuse, and Azure error propagation
- bounded and coordinated retention behavior

Host projects provide compile-time compatibility coverage for Umbraco 15, 16, 17, and 18. CI also validates the packed artifact through minimal .NET 9 and .NET 10 consumers. Storage-backed smoke tests remain an explicit local or isolated-CI operation because they require Azure Storage or Azurite and a dedicated database for each Umbraco major. Database reuse is prohibited because host startup may apply forward-only schema and content migrations. The smoke script therefore enables unattended install but explicitly disables unattended upgrade, so it can never migrate an existing database in place.

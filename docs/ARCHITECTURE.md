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
  - startup config/connectivity/container checks
- `AzureBlobCacheRetentionCleanupHostedService`
  - scheduled retention cleanup for ImageSharp cache blobs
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
5. smoke middleware is added only if `AF_SMOKE_TESTS=1`
6. startup and retention hosted services are registered

## Startup Flow

1. Read `Media` and `ImageSharp` Azure Blob sections.
2. Check required keys (`ConnectionString`, `ContainerName`).
3. Verify account connectivity (`GetPropertiesAsync`).
4. Ensure media/cache containers exist.
   - create when missing
5. Continue boot only on success.

## Storage Layout Behavior

Recommended topology:

- separate containers (`<host>-media`, `<host>-cache`)

Supported topology:

- shared container with explicit prefixes:
  - media: `ContainerRootPath = media`
  - cache: `ContainerRootPath = cache`

The effective ImageSharp root is resolved once from the named filesystem options. An empty root becomes `cache`; an explicit root is normalized and preserved. The retention service reads the same options and enumerates only that effective prefix.

## Error Handling Model

### Startup

- invalid configuration or connectivity error blocks startup
- logs are emitted with prefix `[AFUABMS]`

## Diagnostics Model

When `AF_SMOKE_TESTS=1` and the host environment is Development, middleware exposes:

- liveness route (`/smoke/health`)
- storage reachability route (`/smoke/debug-test`)
- storage write/read route (`/smoke/media-upload`)

These routes are disabled by default.

The upload route deletes its temporary test blob after the read-back check. Requests outside Development are delegated to the remaining pipeline even if the feature flag is set.

## Test Boundaries

The automated test project targets .NET 9 and .NET 10. It protects:

- composer ordering relative to Umbraco ImageSharp
- cache-root normalization and listing-prefix isolation
- Development-only exposure of smoke endpoints

Host projects provide compile-time compatibility coverage for Umbraco 15, 16, 17, and 18. Storage-backed smoke tests remain an explicit local or isolated-CI operation because they require Azure Storage or Azurite and an Umbraco database.

# Configuration

## Configuration Roots

- Official named filesystem settings are under `Umbraco:Storage:AzureBlob`.
- Package-specific startup settings are under `AFUABMS` to avoid being interpreted as a named filesystem by the official Azure Blob JSON schema.

## Required Sections

- `Umbraco:Storage:AzureBlob:Media`
- `Umbraco:Storage:AzureBlob:ImageSharp`

## Required Keys

Required in both `Media` and `ImageSharp`:

- `ConnectionString`
- `ContainerName`

Additionally required in `ImageSharp` by the official named-filesystem JSON schema:

- `VirtualPath`

If one section or one required key is missing, startup fails.

## Optional Keys

Optional in both sections:

- `ContainerRootPath`

Optional in `Media` only:

- `VirtualPath`

Optional in `ImageSharp` only:

- `CacheRetention`

`CacheRetention` is optional in `ImageSharp`; it is listed separately because it is not a filesystem option and is consumed only by this package.

### Notes

- `Media.ContainerRootPath` isolates media blobs inside a container.
- `ImageSharp.ContainerRootPath` is the complete ImageSharp cache prefix. Empty values default to `cache`.
- `VirtualPath` controls URL path mapping used by the filesystem.

## Startup Validation

Configuration path:

- `AFUABMS:Startup:Mode`

The `Startup` section and `Mode` key are optional. If omitted, the package uses `CreateIfMissing`.

Allowed values:

- `CreateIfMissing` (default): calls `CreateIfNotExistsAsync` through each named provider client.
- `ValidateOnly`: calls `ExistsAsync` and blocks startup when a container is absent; it does not create containers.

An unsupported value blocks startup before Azure Storage is contacted. Both modes preserve the named provider client factory, credentials, endpoint, retry, and transport configuration. Azure authorization failures are propagated and are not reported as missing containers.

## ImageSharp Cache Retention

Configuration path:

- `Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention`

The section and all its keys are optional. When the section is omitted, normal retention cleanup remains disabled.

A value that cannot be converted to its type, such as `"NumberOfDays": "ninety"`, blocks application startup. When such a value is introduced while the application runs, cleanup pauses with a warning and resumes after the configuration is corrected.

| Key | Required | Default | Validation |
| --- | --- | --- | --- |
| `Enabled` | No | `false` | Boolean. |
| `NumberOfDays` | No | `90` | Clamped to `1`-`36500` days (100 years). |
| `MaxBlobsPerSweep` | No | `10000` | Clamped to `1`-`1000000`. |
| `SweepJitterSeconds` | No | `300` | Clamped to `0`-`3600`. |
| `SweepIntervalHours` | No | `12` | Interval between complete sweeps in normal mode. Clamped to `1`-`8760` hours. |
| `BacklogSweepDelaySeconds` | No | `300` | Delay before resuming a sweep that stopped at `MaxBlobsPerSweep`. Clamped to `5`-`86400`. |
| `DisabledCheckIntervalSeconds` | No | `300` | How often the configuration is read again while cleanup is disabled. Clamped to `5`-`86400`. |
| `ScheduleCheckIntervalSeconds` | No | `60` | Longest wait between configuration checks while a sweep is scheduled. Clamped to `1`-`3600`. |
| `RetryDelaySeconds` | No | `60` | Delay before a new attempt after a failed or skipped sweep. Clamped to `5`-`3600`. |
| `LeaseDurationSeconds` | No | `60` | Duration of the coordination lease. Clamped to the Azure limits `15`-`60`. |
| `LeaseRenewalIntervalSeconds` | No | `30` | Lease renewal interval. Clamped to `5` and at most `LeaseDurationSeconds` minus `5`. |
| `TestModeEnable` | No | `false` | Boolean. |
| `TestModeSweepSeconds` | No | `30` | Minimum effective value: `5`. |
| `TestModeMaxAgeMinutes` | No | `10` | Minimum effective value: `1`. |

The cleanup service enumerates only the effective ImageSharp cache prefix. It does not scan alternate or fallback roots.

Before enumerating, an instance acquires a renewable Azure Blob lease on `<effective-cache-prefix>/.af-cache-retention.lock` for `LeaseDurationSeconds` (60 seconds by default). The lease is renewed every `LeaseRenewalIntervalSeconds` (30 seconds by default) and released after the sweep. When another instance owns it, the local sweep is skipped. If renewal fails, lease loss cancels the active sweep before further storage work is scheduled. The coordination blob is never deleted by retention.

Behavior:

- normal mode:
  - cleanup active only when `Enabled=true`
  - max age set by `NumberOfDays`, clamped to `1`-`36500` days
  - sweep interval set by `SweepIntervalHours` (12 hours by default) plus randomized `SweepJitterSeconds`
- test mode (`TestModeEnable=true`):
  - cleanup forced active
  - max age set by `TestModeMaxAgeMinutes`
  - sweep interval set by `TestModeSweepSeconds`
- both modes:
  - stop each enumeration after `MaxBlobsPerSweep` entries
  - store the listing position on the coordination blob when the limit is reached, and resume from it after `BacklogSweepDelaySeconds` (or after the test-mode interval when it is shorter)
  - restart from the beginning of the cache prefix after a complete pass, or when the stored position is rejected by the service
  - continue after an individual blob deletion failure
  - read the configuration again every `DisabledCheckIntervalSeconds` while cleanup is disabled, and at least every `ScheduleCheckIntervalSeconds` while a sweep is scheduled, so a reloaded configuration takes effect without a restart
  - retry after `RetryDelaySeconds` when a sweep fails, its settings are incomplete, or another instance owns the lease
  - log a warning with scanned, deleted, failed, limit-reached, resumed, and duration metrics only when at least one deletion fails

## Recommended Topologies

### 1. Separate Containers (recommended)

- `Media.ContainerName = umbraco17-media`
- `ImageSharp.ContainerName = umbraco17-cache`

Expected behavior:

- media blobs in `umbraco17-media`
- cache blobs in `umbraco17-cache` under `cache/...`

### 2. Shared Container (supported)

- `Media.ContainerName = umbraco17`
- `ImageSharp.ContainerName = umbraco17`

Use explicit isolation:

- `Media.ContainerRootPath = media`
- `ImageSharp.ContainerRootPath = cache`

Without explicit isolation, media/cache overlap may occur.

For multi-tenant containers, use a tenant-specific complete cache root such as `site-a/cache`. The same resolved value is used for ImageSharp writes and retention cleanup.

## Full Examples

### Example A: Minimal required keys (separate containers)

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
          "ContainerName": "umbraco17-media"
        },
        "ImageSharp": {
          "ConnectionString": "DefaultEndpointsProtocol=http;AccountName=azurite-storage;AccountKey=...;BlobEndpoint=http://127.0.0.1:10000/azurite-storage;",
          "ContainerName": "umbraco17-cache",
          "VirtualPath": "~/media"
        }
      }
    }
  }
}
```

### Example B: Shared container with explicit roots

```json
{
  "AFUABMS": {
    "Startup": {
      "Mode": "ValidateOnly"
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
          "VirtualPath": "~/media"
        }
      }
    }
  }
}
```

### Example C: Separate containers with explicit roots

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
          "ContainerName": "umbraco17-media",
          "ContainerRootPath": "media",
          "VirtualPath": "~/media"
        },
        "ImageSharp": {
          "ConnectionString": "DefaultEndpointsProtocol=http;AccountName=azurite-storage;AccountKey=...;BlobEndpoint=http://127.0.0.1:10000/azurite-storage;",
          "ContainerName": "umbraco17-cache",
          "ContainerRootPath": "cache",
          "VirtualPath": "~/media"
        }
      }
    }
  }
}
```

## Passwordless Authentication

The official storage provider accepts a Blob service URI in `ConnectionString` and supports a custom `BlobContainerClient` factory. The package startup and retention services reuse that factory.

For an Azure-hosted application:

1. Set `ConnectionString` in both named sections to `https://<account>.blob.core.windows.net`.
2. Configure both named provider options with `TryCreateBlobContainerClientUsingUri` and `ManagedIdentityCredential`.
3. Assign `Storage Blob Data Contributor` at the narrowest practical scope when the application uses the complete media, ImageSharp cache, and retention workflow.
4. Pre-provision containers and use `ValidateOnly` when the identity must not create containers.

`Storage Blob Data Reader` covers the `ValidateOnly` existence check but does not cover the package's runtime writes, deletes, or retention lease. Use `DefaultAzureCredential` for local passwordless development when it matches the development environment. Prefer a specific `ManagedIdentityCredential` for production Azure hosting so unexpected developer credentials cannot be selected. Validate the deployed identity and role assignment with the opt-in procedure in [Testing](TESTING.md). See [Azure SDK authentication best practices](https://learn.microsoft.com/en-us/dotnet/azure/sdk/authentication/best-practices) and the [Azure Blob passwordless quickstart](https://learn.microsoft.com/en-us/azure/storage/blobs/storage-quickstart-blobs-dotnet).

## Shared Account Naming Convention

For multiple Umbraco hosts sharing one storage account:

- Umbraco 15: `umbraco15-media`, `umbraco15-cache`
- Umbraco 16: `umbraco16-media`, `umbraco16-cache`
- Umbraco 17: `umbraco17-media`, `umbraco17-cache`
- Umbraco 18: `umbraco18-media`, `umbraco18-cache`

This prevents cross-host blob mixing.

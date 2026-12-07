# User Guide

## Audience

This guide is for Umbraco developers and operators who install and configure the package. The package does not add a separate backoffice user interface.

## Install

```bash
dotnet add package AF.Umbraco.Azure.Blob.Media.Storage --version 1.0.0
```

No additional package call is required in `Program.cs`; Umbraco discovers the package composer automatically.

## Configure Storage

Configure both:

- `Umbraco:Storage:AzureBlob:Media`
- `Umbraco:Storage:AzureBlob:ImageSharp`

Each section requires a connection string and container name. The named `ImageSharp` filesystem also requires `VirtualPath`. Separate media and cache containers are recommended. If one container is shared, configure distinct roots.

The default startup mode creates missing containers. Use `AFUABMS:Startup:Mode=ValidateOnly` when containers are pre-provisioned and the application must not create them.

For passwordless Azure hosting, add `Azure.Identity` to the host, use the Blob service URI instead of a secret-bearing connection string, and configure the provider clients with an explicit `ManagedIdentityCredential`. Grant `Storage Blob Data Contributor` at the narrowest practical scope for normal media and cache operation. Operators can use the isolated procedure in [Testing](../TESTING.md) to verify the deployed identity, RBAC, and `ValidateOnly` behavior before production rollout.

See [Configuration](../CONFIGURATION.md) for complete examples.

## Verify the Installation

1. Start Umbraco and confirm that no `[AFUABMS]` startup error is logged.
2. Upload an image in the Media section.
3. Open the original image.
4. Request a resized or cropped version.
5. Confirm that the original exists in the media container and the transformed result exists under the ImageSharp cache root.

## Enable Retention

Retention is optional and disabled by default. Enable it only after confirming the cache container and effective prefix. The cleanup removes blobs older than the configured age and cannot restore deleted cache entries; ImageSharp regenerates them when requested again. `NumberOfDays` is clamped to `1`-`36500` days. The sweep interval, the retry and backlog delays, and the lease timing can be tuned in the same `CacheRetention` section; see [Configuration](../CONFIGURATION.md#imagesharp-cache-retention) for keys, defaults, and limits. In multi-instance deployments, a renewable lease allows only one instance to sweep a cache root at a time.

## Common Problems

### Startup is blocked

Check the required sections, connection strings or service URIs, container names, startup mode, network access, and Azure permissions. A `401` or `403` indicates an authentication or authorization problem; it is not treated as a missing container.

### Original images work but crops do not

Check ImageSharp configuration, the cache container, the effective cache root, and HMAC configuration for the installed Umbraco version.

### Smoke endpoints return 404

They are available only when the host runs in Development with `AF_SMOKE_TESTS=1`.

The image transformation smoke endpoint also requires the request host to be loopback (`localhost`, `127.0.0.1`, or `::1`). Transformation URLs are generated through Umbraco so an imaging HMAC key, when configured, is applied to every resize request.

### Media is missing after changing configuration

Confirm that the configured container and `ContainerRootPath` still point to the existing blobs. Changing a root does not move existing objects.

## Support

Open a repository issue for reproducible defects without including credentials, connection strings, HMAC keys, database passwords, or private storage URLs.

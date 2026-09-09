# Technical Manual

## Purpose

AF Umbraco Azure Blob Media Storage automatically configures the official Umbraco Azure Blob media filesystem and ImageSharp cache. It also provides startup validation, optional cache retention, and Development-only smoke endpoints.

## Supported Runtime Matrix

| Umbraco | Host target |
|---|---|
| 15.x | .NET 9 and .NET 10 |
| 16.x | .NET 9 and .NET 10 |
| 17.x | .NET 10 |
| 18.x | .NET 10 |

## Local Setup

1. Install .NET SDK 10. The SDK can build both package target frameworks.
2. Provide SQL Server for the compatibility host.
3. Provide Azure Blob Storage or Azurite.
4. Copy required values into the selected host's git-ignored `appsettings.Local.json`.
5. Keep tracked configuration files unchanged and free of secrets.

See [Configuration](../CONFIGURATION.md) for the complete schema.

## Build and Test

```bash
dotnet restore src/AF.Umbraco.Azure.Blob.Media.Storage.sln
dotnet build src/AF.Umbraco.Azure.Blob.Media.Storage.sln -c Release --no-restore --maxcpucount:1 /p:GeneratePackageOnBuild=false
dotnet test src/AF.Umbraco.Azure.Blob.Media.Storage.Tests/AF.Umbraco.Azure.Blob.Media.Storage.Tests.csproj -c Release --no-build --no-restore
dotnet format src/AF.Umbraco.Azure.Blob.Media.Storage.sln --verify-no-changes --no-restore
```

Build hosts sequentially because parallel builds can contend for generated Umbraco schema files.

## Run and Debug

VS Code exposes Kestrel and IIS Express profiles for each compatibility host. Select the profile matching the Umbraco major being validated. The shared port matrix is documented in the root README.

## Startup Behavior

Startup is blocked when:

- a required Azure Blob section is absent;
- a connection string or container name is empty;
- the connection string is malformed;
- Azure Storage connectivity fails;
- a required container cannot be ensured.

Review `[AFUABMS]` log entries for the failing section and operation.

## Cache Retention

Retention is disabled by default. When enabled, it lists and deletes only blobs below the effective ImageSharp `ContainerRootPath`. Empty roots resolve to `cache`.

In load-balanced deployments, each application instance currently runs its own retention service. Schedule and storage impact must be evaluated before enabling retention on multiple nodes.

## Deployment

1. Provision the database, storage account, and containers.
2. Provide secrets through the deployment platform.
3. Install the validated NuGet package version.
4. Keep `AF_SMOKE_TESTS` disabled.
5. Start one instance and verify startup logs.
6. Validate media upload, original delivery, ImageSharp transformation, and cache creation.
7. Scale out only after the first instance passes validation.

## Packaging and Release

Package versioning is controlled by the changelog and project manifest. During development, keep the published version unchanged and record pending changes under `Unreleased`.

The manual GitHub Actions workflow builds, tests, packs, and uploads a NuGet artifact. Publishing to NuGet remains a separate controlled action.

## Rollback

1. Stop new deployments.
2. Restore the previously validated NuGet version.
3. Redeploy without changing media containers.
4. Verify startup, media reads, and ImageSharp cache reads.
5. Investigate logs before reattempting the upgrade.

Package rollback does not remove blobs. Any storage migration must have its own backup and reversal procedure.

## Troubleshooting

- Configuration failure: verify both named sections and required keys.
- Authorization failure: verify account-level checks, container creation, listing, and blob permissions.
- Image transformations missing: verify that the ImageSharp container and effective root contain generated cache blobs.
- Host build lock: rebuild compatibility hosts sequentially.
- Smoke route unavailable: verify Development environment and `AF_SMOKE_TESTS=1`.

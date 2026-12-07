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
2. Provide SQL Server with a dedicated database for each compatibility host: `UMBRACO_15_FOR_PACKAGES`, `UMBRACO_16_FOR_PACKAGES`, `UMBRACO_17_FOR_PACKAGES`, and `UMBRACO_18_FOR_PACKAGES`. Never reuse a database across Umbraco majors because startup migrations can make it incompatible with an earlier host.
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
- Azure Storage rejects access;
- a required container cannot be created in `CreateIfMissing` mode or does not exist in `ValidateOnly` mode.

Review `[AFUABMS]` log entries for the failing section and operation.

Startup uses the named provider clients. Managed Identity, custom endpoints, client options, and retry policies configured through the official provider apply to the fail-fast checks as well as runtime storage operations.

For passwordless Azure deployments, grant `Storage Blob Data Contributor` at the narrowest practical scope for both pre-provisioned containers and use `ValidateOnly` to prevent application-driven container provisioning. Before deployment approval, run the opt-in Managed Identity integration test from the target Azure hosting environment as described in [Testing](../TESTING.md). The test verifies startup validation, missing-container non-creation, and the upload, download, lease, and delete permissions used at runtime.

## Cache Retention

Retention is disabled by default. When enabled, it lists and deletes only blobs below the effective ImageSharp `ContainerRootPath`. Empty roots resolve to `cache`. The normal-mode `NumberOfDays` value is clamped to `1`-`36500` days before conversion to a retention interval.

In load-balanced deployments, instances coordinate through a renewable Azure Blob lease. Only the lease owner enumerates and deletes during a sweep, and expected blob or lease contention is classified by Azure service error code and skipped without an operational warning. Unrelated storage conflicts continue through normal failure handling. Renewal failure cancels the active sweep before it can continue without guaranteed ownership. `MaxBlobsPerSweep` bounds storage work, and a sweep stopped by that bound stores its listing position on the lease blob so the next sweep resumes where it stopped; `SweepJitterSeconds` spreads schedules, the sweep interval, backlog delay, retry delay, and lease timing are configurable in the same section, and a sweep with deletion failures logs a warning that reports scanned, deleted, failed, limit-reached, resumed, and duration metrics. Successful sweeps are not logged.

## Deployment

1. Provision the database, storage account, and containers.
2. Provide secrets through the deployment platform.
3. Install the published NuGet package version `1.0.0`.
4. Keep `AF_SMOKE_TESTS` disabled.
5. Run the Managed Identity integration test when passwordless authentication is configured.
6. Start one instance and verify startup logs.
7. Validate media upload, original delivery, ImageSharp transformation, and cache creation.
8. Scale out only after the first instance passes validation.

## Packaging and Release

Package versioning is controlled by the changelog and project manifest. During development, keep the published version unchanged and record pending changes under `Unreleased`.

GitHub Actions builds, tests, creates an ephemeral package, and validates it through minimal .NET 9 and .NET 10 consumers. Only a manually dispatched workflow uploads the NuGet artifact. Publishing to NuGet remains a separate controlled action.

## Rollback

1. Stop new deployments.
2. Restore the previously validated NuGet version.
3. Redeploy without changing media containers.
4. Verify startup, media reads, and ImageSharp cache reads.
5. Investigate logs before reattempting the upgrade.

Package rollback does not remove blobs. Any storage migration must have its own backup and reversal procedure.

## Troubleshooting

- Configuration failure: verify both named sections and required keys.
- Authorization failure: verify the selected startup mode, container existence/creation, blob data operations, retention listing/deletion, and lease permissions.
- Image transformations missing: verify the imaging HMAC configuration, then confirm that the ImageSharp container and effective root contain generated cache blobs. Smoke transformation URLs are generated through Umbraco's registered image URL generator so configured authorization is exercised.
- Host build lock: rebuild compatibility hosts sequentially.
- Smoke route unavailable: verify Development environment and `AF_SMOKE_TESTS=1`.

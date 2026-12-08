# Testing

## Test Layers

The repository uses three complementary verification layers:

1. Unit tests protect deterministic package behavior on .NET 9 and .NET 10.
2. Compatibility-host builds verify that the package compiles with Umbraco 15, 16, 17, and 18.
3. Storage-backed smoke checks verify startup and basic media I/O against Azurite or Azure Blob Storage.

## Automated Tests

```bash
dotnet restore src/AF.Umbraco.Azure.Blob.Media.Storage.sln
dotnet build src/AF.Umbraco.Azure.Blob.Media.Storage.sln -c Release --no-restore --maxcpucount:1 /p:GeneratePackageOnBuild=false
dotnet test src/AF.Umbraco.Azure.Blob.Media.Storage.Tests/AF.Umbraco.Azure.Blob.Media.Storage.Tests.csproj -c Release --no-build --no-restore
```

The current regression suite verifies:

- composer ordering after Umbraco ImageSharp composition;
- normalization and isolation of the effective ImageSharp cache root;
- Development-only exposure of diagnostic routes, and liveness reporting the Umbraco runtime level instead of an unconditional `ok`;
- provider-client reuse and `CreateIfMissing`/`ValidateOnly` startup behavior;
- missing-container and Azure `403` error propagation;
- bounded retention sweeps, distributed-lease contention and loss, lock exclusion, per-blob failure isolation, and cancellation;
- resumable retention sweeps across instances, stored-cursor encoding, and restart after a rejected cursor;
- startup blocking and runtime pausing for malformed retention values;
- defaults, configured values, test-mode behavior, and safety bounds of the retention and lease intervals;
- Azure Blob ImageSharp cache resolution, cache miss, overwrite/read-back, and authorization propagation;
- smoke upload/overwrite/read/delete plus HMAC-aware `width`, `height`, `mode=crop`, `v`, and missing-media request coverage.

The storage-independent suite currently runs 63 tests on each target framework. Five additional Azurite regression tests and one Azure Managed Identity integration test are discovered but skipped unless their environments are explicitly configured. CI configures Azurite, so only the Managed Identity test is skipped there.

## Coverage

Every `dotnet test` run measures coverage with `coverlet.msbuild`, configured in the test project. The measurement includes only the package assembly `AF.Umbraco.Azure.Blob.Media.Storage` and skips members marked as generated or excluded from coverage. The run fails when the total line or branch coverage of that assembly is below **70%** on any target framework.

The threshold is the floor of the storage-independent suite, so it holds with and without the opt-in Azurite and Azure tests. Reference values on .NET 10:

| Run | Line | Branch |
| --- | --- | --- |
| Storage-independent tests only | 71.3% | 71.6% |
| With the Azurite regression tests (CI) | 86.6% | 80.4% |

Change the threshold only in the test project (`Threshold`, `ThresholdType`, and `ThresholdStat`), never in CI commands, and never lower it to make a change pass. Each run writes a Cobertura file for each target framework to `src/AF.Umbraco.Azure.Blob.Media.Storage.Tests/TestResults/coverage/`. Generate a local HTML report with the ReportGenerator tool pinned in the repository tool manifest:

```bash
dotnet tool restore
dotnet reportgenerator "-reports:src/AF.Umbraco.Azure.Blob.Media.Storage.Tests/TestResults/coverage/*.cobertura.xml" "-targetdir:coverage-report" "-reporttypes:HtmlInline"
```

## Continuous Integration Reports

The [`Build and Verify Package`](../.github/workflows/build-and-verify-package.yaml) workflow installs .NET 9 and .NET 10, starts Azurite in a container, and runs the test project on both target frameworks with the Azurite regression tests enabled. The Azure Managed Identity test stays skipped in CI.

The workflow publishes the reports on every run that is not cancelled, including failed runs:

- a coverage summary in the job summary;
- the `test-reports` artifact, with JUnit XML and TRX test results for each target framework, the Cobertura coverage files, and the HTML coverage report.

## Azurite Lease Regressions

The opt-in integration tests create uniquely named temporary containers. One test keeps the first retention lease active and verifies that a competing coordinator returns without a lease, leaves the owner uninterrupted, and emits no log entry. A second test breaks the lease externally, waits for renewal failure, verifies that lease loss is signalled, and confirms safe reacquisition by another coordinator. A third test acquires a 15-second lease renewed every 5 seconds and verifies that it is still owned after 20 seconds. A fourth test stores and clears the sweep cursor on the lease blob across lease reacquisition. A fifth test runs successive bounded sweeps with real service continuation markers and verifies that every expired cache blob is deleted while the coordination blob and blobs outside the cache prefix are preserved. Each temporary container is deleted in a `finally` block.

Provide an Azurite connection string and run the test on both target frameworks:

```bash
AFUABMS_AZURITE_CONNECTION_STRING="<azurite-connection-string>" \
  dotnet test src/AF.Umbraco.Azure.Blob.Media.Storage.Tests/AF.Umbraco.Azure.Blob.Media.Storage.Tests.csproj \
  -c Release --filter "Category=Azurite"
```

Use only a local Azurite account intended for automated tests. The test creates and deletes containers whose names begin with `afuabms-it-`.

## Azure Managed Identity, RBAC, and ValidateOnly Verification

Run the opt-in Azure integration test from an Azure compute resource with Managed Identity enabled. Use pre-provisioned, non-production containers dedicated to verification. Assign `Storage Blob Data Contributor` to the identity at the narrowest practical scope for both containers and allow time for the role assignment to propagate.

```bash
AFUABMS_AZURE_BLOB_SERVICE_URI="https://<account>.blob.core.windows.net" \
AFUABMS_AZURE_MEDIA_CONTAINER="<verification-media-container>" \
AFUABMS_AZURE_CACHE_CONTAINER="<verification-cache-container>" \
  dotnet test src/AF.Umbraco.Azure.Blob.Media.Storage.Tests/AF.Umbraco.Azure.Blob.Media.Storage.Tests.csproj \
  -c Release --filter "Category=AzureManagedIdentity"
```

For a user-assigned identity, also set `AFUABMS_AZURE_MANAGED_IDENTITY_CLIENT_ID` to its client ID. When that variable is omitted, the test selects the system-assigned identity. No connection string, account key, shared access signature, Azure CLI credential, or developer credential is accepted by this test.

The test performs these checks against both configured containers:

- authenticates with `ManagedIdentityCredential` and runs the package startup service in `ValidateOnly` mode;
- verifies a deliberately absent, uniquely named container is rejected and remains absent;
- uploads, downloads, leases, and deletes a uniquely named blob under `afuabms-verification/`;
- deletes each probe blob in a `finally` block and never creates or deletes a container.

An Azure `401` indicates an identity configuration problem. A `403` normally indicates that the data-plane role is missing, scoped incorrectly, or has not propagated. A missing configured container causes the expected `ValidateOnly` startup failure.

## Formatting

```bash
dotnet format src/AF.Umbraco.Azure.Blob.Media.Storage.sln --verify-no-changes --no-restore
```

## Storage-Backed Smoke Checks

Provide credentials through environment variables and run:

```bash
scripts/run-host-smoke.sh src/Umbraco.Cms.17.x/Umbraco.Cms.17.x.csproj net10.0 5057 umbraco17
```

Required environment variables:

- `AZURE_BLOB_CONNECTION_STRING`
- `UMBRACO_DB_DSN`
- `UMBRACO_UNATTENDED_PASSWORD`

Umbraco 18 also requires `UMBRACO_HMAC_SECRET_KEY`.

Optional environment variable:

- `UMBRACO_DB_PROVIDER`

Provide `UMBRACO_DB_DSN` separately for every host and point it to a database dedicated to that Umbraco major:

| Host | Recommended database |
| --- | --- |
| Umbraco 15 | `UMBRACO_15_FOR_PACKAGES` |
| Umbraco 16 | `UMBRACO_16_FOR_PACKAGES` |
| Umbraco 17 | `UMBRACO_17_FOR_PACKAGES` |
| Umbraco 18 | `UMBRACO_18_FOR_PACKAGES` |

Do not reuse a smoke database across major versions. Startup can migrate its schema and stored content forward, while downgrade migrations are not supported. Unattended upgrade is disabled: every compatibility host declares `Umbraco:CMS:Unattended:UpgradeUnattended` as `false` and the smoke script writes the same value explicitly, so a database belonging to another major is never migrated without confirmation or backup.

The host process itself still starts and listens. What fails is Umbraco: its migration plan refuses the unsupported source state, the runtime stops in `BootFailed`, and every request routed through Umbraco answers `500`. Because the smoke routes are served by the pre-pipeline filter, they remain reachable in that state, so `/smoke/health` reports the runtime level and the smoke script requires `"runtimeLevel":"Run"` before running any further check. With the common Azure Blob and unattended-install variables already exported, run every host with its own DSN:

```bash
UMBRACO_DB_DSN="<dsn-for-UMBRACO_15_FOR_PACKAGES>" scripts/run-host-smoke.sh src/Umbraco.Cms.15.x/Umbraco.Cms.15.x.csproj net9.0 5055 umbraco15
UMBRACO_DB_DSN="<dsn-for-UMBRACO_16_FOR_PACKAGES>" scripts/run-host-smoke.sh src/Umbraco.Cms.16.x/Umbraco.Cms.16.x.csproj net9.0 5056 umbraco16
UMBRACO_DB_DSN="<dsn-for-UMBRACO_17_FOR_PACKAGES>" scripts/run-host-smoke.sh src/Umbraco.Cms.17.x/Umbraco.Cms.17.x.csproj net10.0 5057 umbraco17
UMBRACO_DB_DSN="<dsn-for-UMBRACO_18_FOR_PACKAGES>" scripts/run-host-smoke.sh src/Umbraco.Cms.18.x/Umbraco.Cms.18.x.csproj net10.0 5058 umbraco18
```

When `UMBRACO_DB_DSN` is missing, the script exits before creating local configuration and reports the recommended database for the selected host. Verify all four mappings without starting a host:

```bash
scripts/test-run-host-smoke.sh
```

The smoke script requires `curl`, `dotnet`, and `jq`. It creates a git-ignored local configuration that installs unattended on an empty database and never upgrades an existing one, starts the selected host in Development, requires the running Umbraco runtime level reported by the liveness route, then checks media upload/overwrite/read/delete, ImageSharp transformations, and missing-media behavior, stops the host, and then restores any pre-existing local configuration. Transformation URLs are generated through Umbraco's registered `IImageUrlGenerator`, so hosts with an imaging HMAC key exercise authenticated ImageSharp requests.

## Release Verification

Create and verify a package after the solution build and tests:

```bash
dotnet pack src/AF.Umbraco.Azure.Blob.Media.Storage/AF.Umbraco.Azure.Blob.Media.Storage.csproj -c Release --no-build -o output
scripts/verify-package.sh output/AF.Umbraco.Azure.Blob.Media.Storage.<version>.nupkg
```

The verifier checks the package ID, dependency ranges, README, XML documentation, assemblies for .NET 9 and .NET 10, expected runtime types, and loading from a minimal consumer on both target frameworks. The [`Build and Verify Package`](../.github/workflows/build-and-verify-package.yaml) workflow performs this ephemeral package verification on pull requests and `main`; only manually dispatched runs upload the artifact. That workflow never publishes to NuGet: it has no push step and no API key, and publication to nuget.org stays a manual, deliberate action.

Before publishing:

- run unit tests on both target frameworks;
- build all compatibility hosts sequentially;
- run at least one real or Azurite-backed media upload and ImageSharp transformation;
- run the Managed Identity integration test from the target Azure hosting environment when passwordless authentication is part of the release;
- run `dotnet list package --vulnerable --include-transitive`;
- run the package verifier and inspect the generated `.nuspec`, README, XML documentation, and assemblies.

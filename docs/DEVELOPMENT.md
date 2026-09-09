# Development

## Prerequisites

- .NET SDK supporting `net9.0` and `net10.0`
- Azurite or Azure Storage account
- SQL Server (for local Umbraco host samples)

## Build Package

```bash
dotnet build src/AF.Umbraco.Azure.Blob.Media.Storage/AF.Umbraco.Azure.Blob.Media.Storage.csproj
```

## Verify Formatting and Tests

```bash
dotnet format src/AF.Umbraco.Azure.Blob.Media.Storage.sln --verify-no-changes --no-restore
dotnet test src/AF.Umbraco.Azure.Blob.Media.Storage.Tests/AF.Umbraco.Azure.Blob.Media.Storage.Tests.csproj -c Release
```

Set `AFUABMS_AZURITE_CONNECTION_STRING` and filter on `Category=Azurite` to run the storage-backed lease-contention and forced lease-loss regressions. Each test uses and deletes a uniquely named `afuabms-it-*` container.

The Azure Managed Identity integration test must run on an Azure host with pre-provisioned verification containers. It validates `ValidateOnly` and the required data-plane RBAC operations without accepting developer credentials. See [Testing](TESTING.md) for its environment variables and isolation requirements.

## Build Host Samples

```bash
dotnet build src/Umbraco.Cms.15.x/Umbraco.Cms.15.x.csproj
dotnet build src/Umbraco.Cms.16.x/Umbraco.Cms.16.x.csproj
dotnet build src/Umbraco.Cms.17.x/Umbraco.Cms.17.x.csproj
dotnet build src/Umbraco.Cms.18.x/Umbraco.Cms.18.x.csproj
```

## Run Host Sample

```bash
dotnet run --project src/Umbraco.Cms.17.x/Umbraco.Cms.17.x.csproj
```

Configure `appsettings.Local.json` for selected host before run.

VS Code provides Kestrel and IIS Express Run and Debug profiles for every compatibility host. The host endpoints are:

| Host | Framework | HTTP | HTTPS |
|---|---|---|---|
| Umbraco 15 | .NET 9 / .NET 10 | `http://localhost:5015` | `https://localhost:44375` |
| Umbraco 16 | .NET 9 / .NET 10 | `http://localhost:5016` | `https://localhost:44376` |
| Umbraco 17 | .NET 10 | `http://localhost:5017` | `https://localhost:44377` |
| Umbraco 18 | .NET 10 | `http://localhost:5018` | `https://localhost:44378` |

For Umbraco 18, set `Umbraco:CMS:Imaging:HMACSecretKey` in the git-ignored `appsettings.Local.json`. Keep the tracked placeholder empty.

## Recommended Local Test Matrix

1. Separate containers with minimal settings.
2. Shared container with explicit `ContainerRootPath` isolation.
3. Validate `ValidateOnly` with pre-existing and missing containers.
4. Validate `CreateIfMissing` with an absent container.
5. Validate Managed Identity or a custom provider client factory.
6. Run two hosts against one cache root and confirm lease contention skips one retention sweep.
7. Media upload and ImageSharp width/height/crop transformations.

## Smoke Endpoints

Enable smoke middleware:

```bash
ASPNETCORE_ENVIRONMENT=Development
AF_SMOKE_TESTS=1
```

Smoke routes intentionally fall through to the remaining pipeline outside Development. The media-upload check removes its temporary blob after validation.

Routes:

- `GET /smoke/health`
- `GET /smoke/debug-test`
- `POST /smoke/media-upload`
- `POST /smoke/image-transform`

The image route accepts only a loopback request host. It generates `width`, `height`, `mode=crop`, and `v` ImageSharp queries through Umbraco's registered `IImageUrlGenerator`, preserving HMAC authorization when configured. It also verifies that a missing media URL returns `404` and deletes its temporary original image.

## Smoke Script

```bash
scripts/run-host-smoke.sh <project_path> <tfm> <port> <container_base>
```

Example:

```bash
scripts/run-host-smoke.sh src/Umbraco.Cms.17.x/Umbraco.Cms.17.x.csproj net10.0 5057 umbraco17
```

Environment overrides:

- `AZURE_BLOB_CONNECTION_STRING`
- `UMBRACO_DB_DSN`
- `UMBRACO_DB_PROVIDER`
- `UMBRACO_UNATTENDED_PASSWORD`
- `UMBRACO_HMAC_SECRET_KEY` for the Umbraco 18 host

`UMBRACO_DB_DSN` is mandatory for every invocation and must point to a database used only by that Umbraco major. Recommended database names are:

| Host | Database |
| --- | --- |
| Umbraco 15 | `UMBRACO_15_FOR_PACKAGES` |
| Umbraco 16 | `UMBRACO_16_FOR_PACKAGES` |
| Umbraco 17 | `UMBRACO_17_FOR_PACKAGES` |
| Umbraco 18 | `UMBRACO_18_FOR_PACKAGES` |

Never reuse one of these databases for another major. Umbraco applies schema and content migrations during startup, and downgrading the resulting database is not supported. When `UMBRACO_DB_DSN` is missing, the script exits before creating local configuration and reports the recommended database for the selected host.

The script requires `curl`, `dotnet`, and `jq` and restores any pre-existing `appsettings.Local.json` when it exits. Validate its database safeguards with:

```bash
scripts/test-run-host-smoke.sh
```

## Debugging Startup Failures

Check logs for `[AFUABMS]` entries.

Typical fail-fast causes:

- missing `Media` or `ImageSharp` section
- missing `ConnectionString` or `ContainerName`
- invalid storage credentials or endpoint
- unsupported `AFUABMS:Startup:Mode`
- insufficient permissions for container existence/creation or blob data operations
- missing pre-provisioned containers in `ValidateOnly` mode

Azure `401` and `403` responses are propagated as authorization failures. They are not converted to missing-container results.

## Verify a Packed Package

The current validated release version is `1.0.15`. Use the exact generated package version when running the verifier.

```bash
dotnet pack src/AF.Umbraco.Azure.Blob.Media.Storage/AF.Umbraco.Azure.Blob.Media.Storage.csproj -c Release --no-build -o output
scripts/verify-package.sh output/AF.Umbraco.Azure.Blob.Media.Storage.<version>.nupkg
```

The verifier checks package metadata, dependency ranges, documentation and assemblies, then restores, builds, and runs minimal consumers on .NET 9 and .NET 10.

## Coding Notes

- Keep package logic based on official Umbraco Azure Blob providers.
- Avoid introducing alternate storage backends in this package.
- Keep code comments, XML documentation, commit messages, and project documentation in English.
- Keep documentation aligned with the compiled surface on every change.

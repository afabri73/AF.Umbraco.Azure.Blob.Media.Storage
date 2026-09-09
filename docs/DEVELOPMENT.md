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
3. Validate startup checks with pre-existing containers.
4. Validate startup checks with missing containers (should be auto-created).
5. Media upload in backoffice (standard Umbraco behavior).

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

The script requires `curl`, `dotnet`, and `jq` and restores any pre-existing `appsettings.Local.json` when it exits.

## Debugging Startup Failures

Check logs for `[AFUABMS]` entries.

Typical fail-fast causes:

- missing `Media` or `ImageSharp` section
- missing `ConnectionString` or `ContainerName`
- invalid storage credentials/endpoint
- insufficient permissions for account connectivity or container creation

## Coding Notes

- Keep package logic based on official Umbraco Azure Blob providers.
- Avoid introducing alternate storage backends in this package.
- Keep code comments, XML documentation, commit messages, and project documentation in English.
- Keep documentation aligned with the compiled surface on every change.

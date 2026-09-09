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
- Development-only exposure of diagnostic routes;
- provider-client reuse and `CreateIfMissing`/`ValidateOnly` startup behavior;
- missing-container and Azure `403` error propagation;
- bounded retention sweeps, distributed-lease contention, lock exclusion, per-blob failure isolation, and cancellation.
- Azure Blob ImageSharp cache resolution, cache miss, overwrite/read-back, and authorization propagation;
- smoke upload/overwrite/read/delete plus `width`, `height`, `mode=crop`, `v`, and missing-media request coverage.

The suite currently runs 30 tests on each target framework.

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

The script requires `curl`, `dotnet`, and `jq`. It creates a git-ignored local configuration, starts the selected host in Development, checks liveness, media upload/overwrite/read/delete, ImageSharp transformations, and missing-media behavior, stops the host, and then restores any pre-existing local configuration.

## Release Verification

Create and verify a package after the solution build and tests:

```bash
dotnet pack src/AF.Umbraco.Azure.Blob.Media.Storage/AF.Umbraco.Azure.Blob.Media.Storage.csproj -c Release --no-build -o output
scripts/verify-package.sh output/AF.Umbraco.Azure.Blob.Media.Storage.<version>.nupkg
```

The verifier checks the package ID, dependency ranges, README, XML documentation, assemblies for .NET 9 and .NET 10, expected runtime types, and loading from a minimal consumer on both target frameworks. CI performs this ephemeral package verification on pull requests and `main`; only manually dispatched runs upload the artifact.

Before publishing:

- run unit tests on both target frameworks;
- build all compatibility hosts sequentially;
- run at least one real or Azurite-backed media upload and ImageSharp transformation;
- run `dotnet list package --vulnerable --include-transitive`;
- run the package verifier and inspect the generated `.nuspec`, README, XML documentation, and assemblies.

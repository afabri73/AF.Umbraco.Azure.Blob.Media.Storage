# Maintenance

## Version and Package Metadata

Update metadata in:

- `src/AF.Umbraco.Azure.Blob.Media.Storage/AF.Umbraco.Azure.Blob.Media.Storage.csproj`

Relevant fields:

- `Version`
- `PackageVersion`
- `PackageReleaseNotes`
- description/title/tags if behavior changes

Keep `umbraco-marketplace.json` aligned with actual runtime behavior.

## Dependency Management

Declared package dependencies:

- `Umbraco.StorageProviders.AzureBlob`
- `Umbraco.StorageProviders.AzureBlob.ImageSharp`

`Umbraco.Cms.Web.Common` is not declared and is no longer referenced by the package at all: the smoke
middleware that needed it now lives in the repository-only `AF.Umbraco.Azure.Blob.Media.Storage.SmokeTests`
project. Do not add it back — see [Dependency Audit](DEPENDENCY_AUDIT.md).

The published package must keep a single public type, `AzureBlobComposer`. Diagnostic and test-only code
belongs in the smoke project, which sets `IsPackable=false`; the package verifier fails when a smoke type
is found in the published assembly.

When upgrading, verify compatibility across all supported Umbraco majors (15/16/17/18).

Run dependency-audit output for the package and all compatibility hosts. Vulnerabilities inherited from a supported Umbraco line must be documented and reviewed before release.

## Operational Regression Checklist

1. Startup checks required config for both `Media` and `ImageSharp`.
2. Startup uses the named provider clients and preserves custom factories.
3. `CreateIfMissing` creates absent containers; `ValidateOnly` never creates them.
4. Azure `401`/`403` failures remain visible and block startup.
5. Cache-retention cleanup respects `ImageSharp:CacheRetention` settings.
6. ImageSharp cache writes under expected container/path layout.
7. Retention enumerates only the effective ImageSharp cache prefix.
8. Retention lease coordination, scan limits, jitter, and failure isolation work as configured.
9. Smoke endpoints are available only when `AF_SMOKE_TESTS=1` in Development.
10. Smoke uploads are removed after validation.
11. Unit tests pass on .NET 9 and .NET 10.
12. The `.nupkg` verifier passes for both consumer target frameworks.

## Documentation Alignment Checklist

When behavior changes, update in same change set:

- `README.md`
- `docs/API_REFERENCE.md`
- `docs/ARCHITECTURE.md`
- `docs/CONFIGURATION.md`
- `docs/DEVELOPMENT.md`
- `docs/PROJECT_STRUCTURE.md`
- `docs/TESTING.md`
- `docs/SECURITY.md`
- `docs/manuals/*`
- `docs/CHANGELOG.md`
- `umbraco-marketplace.json` (if relevant)

At release time, also replace the `Current Release` section of `README.md` with the notes of the new version, and move the previous notes to `Previous Releases`. Those notes must describe the same changes as the changelog section of that version.

The `umbraco-marketplace.json` description is a single paragraph that describes the released capabilities and carries no release notes, so it uses the same content structure as the other AF media storage packages: storage target and supported Umbraco and .NET versions, how media and the ImageSharp cache are stored, supported options, and auto-composition. Update it, together with the identical `Description` in the package `.csproj`, only when a release changes those capabilities.

## Logging Conventions

Use prefix:

- `[AFUABMS]`

Maintain consistent severity:

- `LogInformation`: process lifecycle events only, such as the startup confirmation that a required container is reachable
- `LogCritical`: startup-blocking configuration/connectivity failures
- `LogWarning`: non-blocking anomalies, such as deletion failures during a retention sweep or an invalid configuration reloaded at runtime

Routine operations, including successful retention sweeps and expected lease contention between instances, are not logged. `LogDebug` and `LogTrace` are not used in package code.

## Known Build Caveat

Building multiple host samples in parallel can temporarily lock shared schema files.

If this occurs, build hosts sequentially.

The CI workflow uses `--maxcpucount:1` for the solution build to avoid this lock.

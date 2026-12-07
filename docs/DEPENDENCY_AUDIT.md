# Dependency Audit

## Current Snapshot

Audit date: 2026-12-07.

Command:

```bash
dotnet list src/AF.Umbraco.Azure.Blob.Media.Storage/AF.Umbraco.Azure.Blob.Media.Storage.csproj package --vulnerable --include-transitive
dotnet list src/AF.Umbraco.Azure.Blob.Media.Storage.sln package --vulnerable --include-transitive
```

The package declares only the two storage-provider dependencies it actually owns:

```xml
<PackageReference Include="Umbraco.StorageProviders.AzureBlob" Version="[15.0.0,19.0.0)" />
<PackageReference Include="Umbraco.StorageProviders.AzureBlob.ImageSharp" Version="[15.0.0,19.0.0)" />
```

The package project compiles against the lowest supported Umbraco dependency bound, `15.0.0`. NuGet therefore reports advisories from that dependency graph on both target frameworks. Every one of them is transitive:

| Package | Resolved version | Highest reported severity |
|---|---:|---|
| `Umbraco.Cms.Web.Common` | 15.0.0 | Moderate |
| `MailKit` | 4.8.0 | Moderate |
| `MessagePack` | 2.5.192 | High |
| `MimeKit` | 4.8.0 | Moderate |
| `SixLabors.ImageSharp` | 3.1.5 | High |
| `System.Security.Cryptography.Pkcs` | 9.0.0 | High |
| `System.Security.Cryptography.Xml` | 9.0.0 | High |

These packages are resolved through the supported Umbraco 15 dependency graph; they are not direct implementation dependencies added by this package. Suppressing the audit output or forcing unrelated transitive versions would hide compatibility risk, so neither is applied.

Running the audit without `--include-transitive` reports no vulnerable package, because the project declares no direct dependency carrying an advisory:

```bash
dotnet list src/AF.Umbraco.Azure.Blob.Media.Storage/AF.Umbraco.Azure.Blob.Media.Storage.csproj package --vulnerable
```

### Why `Umbraco.Cms.Web.Common` is not declared directly

The package no longer references `Umbraco.Cms.Web.Common` in any way. The only code that needed it - the smoke middleware and its pipeline filter - now lives in the repository-only `AF.Umbraco.Azure.Blob.Media.Storage.SmokeTests` project, which is never packed. Even if that changed, the dependency would stay undeclared, because both declared storage providers already require it on every supported major:

```text
Umbraco.StorageProviders.AzureBlob            -> Umbraco.Cms.Web.Common
Umbraco.StorageProviders.AzureBlob            -> Umbraco.StorageProviders -> Umbraco.Cms.Web.Common
Umbraco.StorageProviders.AzureBlob.ImageSharp -> Umbraco.Cms.Imaging.ImageSharp -> Umbraco.Cms.Web.Common
```

Declaring it again would add nothing to resolution while making the package the owner of an advisory it cannot remediate: the resolved version is decided by the consuming Umbraco installation, not by this package. The verifier in [`scripts/verify-package.sh`](../scripts/verify-package.sh) asserts that the generated `.nuspec` keeps declaring the two storage providers and never declares `Umbraco.Cms.Web.Common`.

This choice does not change what a consumer installs, and it is not a security mitigation. The effective version of `Umbraco.Cms.Web.Common` remains the one required by the host application: consumers must run a patched Umbraco release for their major. `Umbraco.Cms.Web.Common` 15.0.0, the floor of the supported range, is affected by CVE-2024-10761 (moderate, fixed in 15.1.2).

`Azure.Identity` 1.21.0 is referenced only by the test project for the opt-in Managed Identity integration test. The current NuGet audit reports no advisory for that direct test dependency.

`Umbraco.Cms.Web.Common` is also declared by the repository-only `AF.Umbraco.Azure.Blob.Media.Storage.SmokeTests` project, which needs its pipeline types. That project is never packed, so the declaration is not part of what a consumer installs.

## Compatibility Hosts

The host projects use the latest stable patch available for each supported Umbraco major at the audit date:

| Host | Umbraco CMS | Advisories on the host graph |
|---|---:|---|
| 15.x | 15.4.4 | `Umbraco.Cms` (GHSA-54mj-vcvj-q3v5, moderate), `MessagePack`, `SQLitePCLRaw.lib.e_sqlite3`, `System.Security.Cryptography.Pkcs`, `MailKit`, `MimeKit`, `SixLabors.ImageSharp` |
| 16.x | 16.5.1 | `Umbraco.Cms` (GHSA-vr9v-27gg-qgx4, moderate; GHSA-wr57-hqmp-fgvh, high), `MessagePack`, `SQLitePCLRaw.lib.e_sqlite3`, `System.Security.Cryptography.Pkcs`, `Microsoft.Build.Tasks.Core`, `MailKit`, `MimeKit`, `SixLabors.ImageSharp` |
| 17.x | 17.8.2 | none |
| 18.x | 18.3.2 | none |

Umbraco 17 and 18 report a clean graph. Umbraco 15.4.4 and 16.5.1 still inherit published advisories, including one on `Umbraco.Cms` itself: both are already the latest stable patch of their major, so no upstream patch resolves them. Eliminating every warning would require dropping those supported majors or overriding their dependency graphs without upstream compatibility guarantees, so neither is applied.

These advisories affect the compatibility hosts used for verification, not the published package, whose own graph is listed above.

## Release Decision

Before a release:

1. rerun the audit against current package sources;
2. update every compatibility host to the latest stable patch in its existing major;
3. review fixed versions and upstream Umbraco guidance for every high-severity advisory;
4. block publication if a reachable vulnerability affects this package's runtime paths;
5. update this snapshot and record the decision in the release notes.

Consumers should run the latest supported Umbraco patch for their selected major and perform their own application-level dependency audit.

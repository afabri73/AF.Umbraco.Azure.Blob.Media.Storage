# Changelog

## Unreleased

### Changes

- Made the cache-retention and lease intervals configurable in `Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention`: `SweepIntervalHours`, `BacklogSweepDelaySeconds`, `DisabledCheckIntervalSeconds`, `ScheduleCheckIntervalSeconds`, `RetryDelaySeconds`, `LeaseDurationSeconds`, and `LeaseRenewalIntervalSeconds`. Every key is optional, keeps the previous fixed value as its default, and is clamped to documented bounds, including the 15-60 second Azure lease limit. Existing configurations need no change.
- Resumed bounded cache-retention sweeps from the listing position where the previous sweep stopped. When `MaxBlobsPerSweep` was reached, every sweep restarted from the beginning of the cache prefix, so on caches larger than the limit the same first entries were scanned again and later expired blobs were never examined.
- Stored the sweep continuation token as metadata on the coordination lease blob, written under the active lease, so any instance that acquires the lease resumes from the same position. A complete pass clears it, and a token rejected by the service restarts the listing from the beginning.
- Scheduled the next sweep about five minutes after one that stopped at the limit, instead of after the full 12-hour interval, so a large backlog is drained in bounded batches.
- Added unit and Azurite regression coverage for resumable sweeps with real service markers, cursor storage across lease reacquisition, and rejected cursors.
- Blocked application startup with a critical log when a cache-retention value cannot be converted to its type. Previously the background cleanup service threw on such a value and, with the default host behavior, stopped the application after startup.
- Paused cache-retention cleanup with a warning, instead of stopping the host, when an invalid value is loaded through configuration reload at runtime.
- Added regression coverage for malformed retention values at startup and at runtime.
- Updated the Umbraco 17 compatibility host to Umbraco CMS 17.8.3 with the official Azure Blob providers 17.2.0.
- Updated the Umbraco 18 compatibility host to Umbraco CMS 18.3.2 with the official Azure Blob providers 18.1.0.
- Updated the test project to `Microsoft.NET.Test.Sdk` 18.12.0 and `xunit` 2.9.3.
- Updated the test project to `xunit.runner.visualstudio` 4.0.2.
- Updated the test project to `coverlet.collector` 10.1.1.
- Refreshed the dependency audit snapshot, which now also records the `System.Security.Cryptography.Pkcs` advisory inherited from the lowest supported Umbraco dependency graph.
- Removed the unused `Resources/AzureBlobFileSystem*.resx` files. No code read them, but they were compiled into satellite assemblies shipped in the package.
- Renamed `AzureBlobContainerStartupBootstrap.cs` to `AzureBlobStartupConnectivityHostedService.cs` to match the type it contains.
- Limited the cache-retention logging to anomalies: a sweep now logs a warning, with its scanned, deleted, failed, limit-reached, resumed, and duration metrics, only when at least one deletion fails. Successful sweeps no longer emit an information entry, and lease contention between instances no longer emits a debug entry.
- Added the 2.0.0 release notes to the README, with a pointer to the unreleased changes.
- Enforced a 70% total line and branch coverage threshold on the package assembly, configured in the test project with `coverlet.msbuild`, which replaces `coverlet.collector`. Every `dotnet test` run now measures coverage and fails below the threshold.
- Ran the Azurite regression tests in CI on .NET 9 and .NET 10 against an Azurite container, and published JUnit XML and TRX test results, Cobertura coverage files, and an HTML coverage report as the `test-reports` artifact, with a coverage summary in the job summary.
- Added `JunitXml.TestLogger` 8.1.0 to the test project and pinned ReportGenerator 5.6.3 in a local tool manifest.
- Aligned the Umbraco Marketplace metadata with the content structure of the other AF media storage packages: a single-paragraph description without release notes, documentation and license links to the repository files, descriptive screenshot captions, and tags without the redundant `Blob` and `Umbraco` entries. The NuGet package description and the README tagline now match the marketplace description, and the README states that Umbraco 17 also requires .NET 10.
- Fixed the `All hosts` VS Code compound, which could leave a host, usually Umbraco 18, silently not started: the solution build now runs once as the compound `preLaunchTask`, and the compound uses hidden Kestrel configurations without their own pre-launch build.

## 2.0.0 - 2026-09-11

### Breaking changes

- The public type `AzureBlobSmokeTestsMiddleware` is no longer published. Diagnostic smoke support moved to the repository-only `AF.Umbraco.Azure.Blob.Media.Storage.SmokeTests` project, which is never packed, so `AzureBlobComposer` is now the only public type of the package and the package ships runtime code only. Hosts that referenced the middleware must reference that project instead; installations that only rely on auto-composition are unaffected.

### Changes

- Reported the Umbraco runtime level from the smoke liveness route, which now answers `503` unless Umbraco reached `Run`. The smoke routes are served by the pre-pipeline filter, so they stayed reachable - and answered `ok` - while Umbraco was stopped in a failed boot.
- Required the running runtime level in the smoke script before any further check, so a host started against a database belonging to another Umbraco major is reported as a failure instead of passing liveness, diagnostics, and media upload.
- Corrected the testing and development guides, which stated that such a host fails to boot: the host process starts and keeps listening, while Umbraco stops in `BootFailed` and answers `500` on every request routed through it.
- Added regression coverage for every non-running runtime level and for an unresolvable runtime state.

- Renamed the CI workflow from `build-release-to-nuget.yaml` to `build-and-verify-package.yaml`. The former name suggested that it published the package to NuGet, while it only validates the solution and the generated package; publication remains a manual action.
- Consolidated local build and packaging artifacts under the single git-ignored `_artifacts/` folder.

- Documented that Managed Identity support has not been verified end to end against a live Azure Storage account with RBAC for this release.
- Refreshed the dependency audit snapshot, which now records the advisories inherited by each compatibility host and states that Umbraco 17 and 18 report a clean graph.

- Verified the package through its public API only: the smoke project reaches it the same way a consumer does, so the smoke procedure now also proves that the published surface is sufficient.
- Removed every reference to `Umbraco.Cms.Web.Common` from the package, which no longer needs it at compile time either.
- Failed the package verifier when a smoke type is found in the published assembly.
- Restored the package verifier into a throwaway packages folder. A copy of the same version in the global NuGet cache was resolved instead of the artifact under test, so the verifier could report a stale package as valid.

- Ignored the `output/` packaging directory, so a locally generated `.nupkg` can no longer be committed by accident.

- Removed the redundant `Umbraco.Cms.Web.Common` package reference, which both declared storage providers already require on every supported major, so the package no longer declares a direct dependency carrying an advisory it cannot remediate.
- Added a package-verifier assertion that keeps `Umbraco.Cms.Web.Common` out of the generated `.nuspec` dependencies.
- Documented why that dependency stays undeclared, and that consumers must still run a patched Umbraco release for their major.

- Added the `All hosts` VS Code compound that starts the four Kestrel compatibility hosts in one action, each with its own debug session.
- Replaced the per-project pre-launch builds of the compound configurations with a single solution build task, removing the non-deterministic failures caused by parallel builds of the shared package project.
- Moved every MSBuild log to a distinct git-ignored file pair under `_artifacts/msbuild/` and lowered text-log verbosity to `minimal`.
- Promoted the solution build task to default build task, so the Run Build Task shortcut builds every host instead of a single compatibility host.
- Documented the multi-host debug workflow, its prerequisites, and the expected verification steps in the development guide.

- Generated smoke-test ImageSharp URLs through Umbraco's image URL generator so HMAC-protected transformations remain valid on current compatibility hosts.
- Added regression coverage proving that generated authorization tokens are preserved by the loopback image smoke requests.

- Disabled unattended upgrades in the generated smoke configuration, so a compatibility-host smoke run can no longer apply forward-only schema and content migrations to the database referenced by `UMBRACO_DB_DSN`.
- Declared `Umbraco:CMS:Unattended:UpgradeUnattended` as `false` in the tracked and local configuration of the Umbraco 15, 16, 17, and 18 compatibility hosts, so starting a host manually can no longer migrate an existing database in place either. The value is written explicitly rather than left to the Umbraco default, so an enabled value reintroduced in any other configuration layer cannot survive.
- Documented that unattended upgrade is disabled in both the smoke script and the compatibility hosts, which now fail to boot on a database belonging to another Umbraco major instead of migrating it.

- Removed the misleading Umbraco 17 database fallback from compatibility-host smoke runs.
- Added host-specific database guidance for Umbraco 15, 16, 17, and 18 while keeping an explicit `UMBRACO_DB_DSN` mandatory for every run.
- Added an automated smoke-script regression and CI check for the four dedicated database mappings.

- Clamped normal cache-retention age to `1`-`36500` days before converting it to a runtime interval.
- Prevented extreme `NumberOfDays` values from overflowing and terminating the background cleanup service, including when normal retention is disabled.
- Added regression coverage for the maximum integer retention age in enabled and disabled modes.

- Handled expected coordination-blob contention by Azure service error code, including `BlobAlreadyExists`, `LeaseIdMissing`, and `LeaseAlreadyPresent` responses.
- Preserved propagation of unrelated Azure Blob `409` and `412` failures instead of treating every conflict or precondition failure as normal contention.
- Added deterministic error-classification coverage and an Azurite regression for concurrent retention coordinators.

- Added an opt-in Azure integration test that authenticates exclusively with Managed Identity.
- Added live RBAC verification for blob upload, download, lease, and delete operations in both pre-provisioned containers.
- Added a live regression check proving that `ValidateOnly` rejects a missing container without creating it.
- Documented the Azure-hosted verification procedure, required role assignment, test isolation, and cleanup behavior.

- Restored the original public `AzureBlobSmokeTestsMiddleware` constructor signature for binary compatibility.

- Stopped active cache-retention sweeps when renewable lease ownership can no longer be guaranteed.
- Added an opt-in Azurite regression test for forced lease loss and safe reacquisition.

- Clarified that `VirtualPath` is optional for `Media` but required by the official JSON schema for the named `ImageSharp` filesystem.
- Updated the README, configuration guide, and user guide so required and optional filesystem settings match the generated host schemas.

- Moved the optional startup mode to `AFUABMS:Startup:Mode` so the official Azure Blob JSON schema no longer interprets `Startup` as a named filesystem requiring connection, container, and virtual-path settings.
- Updated all compatibility-host samples, smoke configuration, tests, README, API, architecture, security, development, and user documentation for the corrected configuration path.

- Clarified which Azure Blob settings are required and which startup and retention settings are optional.
- Added explicit default values and validation bounds for every optional startup and cache-retention key in the README and configuration guide.

- Added automated `.nupkg` content, dependency-range, runtime-type, and minimal-consumer verification for .NET 9 and .NET 10.
- Extended package verification to pull requests and main-branch builds while keeping artifact upload restricted to manual runs.
- Updated README, configuration, architecture, API, testing, maintenance, security, project-structure, development, and manual documentation for the current behavior.
- Aligned NuGet and marketplace descriptions with provider-client startup validation, Managed Identity support, and bounded multi-instance retention.

- Added startup, retention, composer, and Azure Blob ImageSharp cache regression coverage on .NET 9 and .NET 10.
- Extended storage smoke coverage to verify upload, overwrite, read-back, final cleanup, ImageSharp `width`, `height`, and crop transformations, non-transform query parameters, and missing-media `404` behavior.

- Added renewable Blob lease coordination for cache retention across multiple application instances.
- Added randomized scheduling, bounded enumeration, per-blob failure isolation, and structured retention metrics.
- Added `MaxBlobsPerSweep` and `SweepJitterSeconds` settings with documented safety bounds.

- Updated startup validation to reuse the named provider clients, preserving custom factories, Managed Identity credentials, endpoints, and retry policies.
- Added `CreateIfMissing` and `ValidateOnly` startup modes with explicit missing-container, timeout, cancellation, and authorization error behavior.
- Added repository-wide English language governance for source comments, XML documentation, project documentation, manuals, and commit messages.
- Added shared editor settings for encoding, line endings, indentation, whitespace, and C# import validation.
- Added .NET 9 and .NET 10 regression tests for ImageSharp cache-root normalization, composer ordering, and Development-only smoke endpoints.
- Updated CI to enforce formatting, build the full compatibility solution sequentially, run automated tests, and report dependency advisories before manual package generation.
- Fixed ImageSharp cache-root handling so the configured `ContainerRootPath` is no longer overridden by the composer and retention enumerates only the same effective prefix.
- Updated retention to create its Azure client from the named provider options, preserving configured client factories and retry behavior.
- Restricted smoke endpoints to Development and removed temporary smoke-upload blobs after validation.
- Hardened the smoke runner with JSON-safe secret handling, Umbraco 18 HMAC validation, prerequisite checks, and restoration of pre-existing local settings.
- Added a documentation index, testing, security, and dependency-audit references, plus English technical and user manuals.
- Added Umbraco 18.x compatibility by widening the Umbraco and Azure Blob storage-provider dependency ranges to `[15.0.0,19.0.0)`.
- Updated `AzureBlobComposer` to use the version-stable single-argument `UmbracoPipelineFilter` constructor and `PrePipeline` property assignment across Umbraco 15-18.
- Added a dedicated `Umbraco.Cms.18.x` compatibility host targeting .NET 10 with Umbraco CMS 18.1.1 and the official Azure Blob providers 18.0.0.
- Added VS Code Run and Debug configurations and matching build tasks for all Umbraco 15.x, 16.x, 17.x, and 18.x hosts.
- Standardized the compatibility-host HTTP/HTTPS ports as `5015`/`44375`, `5016`/`44376`, `5017`/`44377`, and `5018`/`44378`.

## 1.0.0

- First public release.

### Documentation

- Full documentation alignment completed across `README.md` and `docs/*`.
- Updated architecture, API surface, configuration, development, maintenance, and project-structure docs to match the current compiled package behavior.
- Removed references to legacy alternate-provider logic from technical documentation.

### Runtime Behavior

- Composer-centered registration based on official Umbraco Azure Blob providers.
- Startup fail-fast checks implemented via hosted service:
  - required section/key checks
  - storage account connectivity check
  - container ensure/existence check
- Added configurable ImageSharp cache-retention cleanup hosted service.
  - configuration path: `Umbraco:Storage:AzureBlob:ImageSharp:CacheRetention`
  - supports normal mode (`Enabled`, `NumberOfDays`) and test mode (`TestModeEnable`, `TestModeSweepSeconds`, `TestModeMaxAgeMinutes`)
- Optional smoke endpoints available only with `AF_SMOKE_TESTS=1`.

### Configuration Clarity

- Clarified required keys (`ConnectionString`, `ContainerName`) for both `Media` and `ImageSharp`.
- Clarified optional keys (`ContainerRootPath`, `VirtualPath`).
- Added explicit guidance for:
  - separate-container topology (recommended)
  - shared-container topology with explicit root isolation
  - per-host container naming convention for shared storage accounts

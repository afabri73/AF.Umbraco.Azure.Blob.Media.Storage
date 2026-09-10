# Project Structure

## Root

- `.vscode/`
  Shared Run and Debug configurations, the `All hosts` compound, and the MSBuild build tasks.
- `README.md`
  Main package overview and quick-start details.
- `docs/`
  Documentation index, technical references, test/security guidance, and manuals.
- `scripts/`
  Utility scripts (including host smoke runner).
- `src/`
  Package and host sample projects.
- `umbraco-marketplace.json`
  Marketplace metadata.

## Main Package

Path:

- `src/AF.Umbraco.Azure.Blob.Media.Storage/`

Primary runtime folders:

- `Composers/`
  - package auto-composition entry point
- `Bootstrap/`
  - startup hosted service, cache-retention worker, and distributed lease coordinator
- `Configuration/`
  - shared normalization for the effective ImageSharp cache root and startup mode
- `Middlewares/`
  - optional smoke test middleware
- `Resources/`
  - localization resources for package messages

Additional notes:

- `bin/` and `obj/` are build artifacts.
- some empty folders may remain from previous refactors; they are not part of active runtime behavior.

## Automated Tests

- `src/AF.Umbraco.Azure.Blob.Media.Storage.Tests/`

The test project targets .NET 9 and .NET 10 and verifies cache-prefix isolation, composer ordering, smoke-endpoint environment boundaries, startup modes/error propagation, and coordinated bounded retention.

## Host Sample Projects

- `src/Umbraco.Cms.15.x/`
- `src/Umbraco.Cms.16.x/`
- `src/Umbraco.Cms.17.x/`
- `src/Umbraco.Cms.18.x/`

These projects are used for local testing and smoke checks across Umbraco majors.

## Scripts

- `scripts/run-host-smoke.sh`

Automates host startup and smoke endpoint checks.

- `scripts/test-run-host-smoke.sh`

Verifies that every compatibility host requires an explicit DSN and reports its dedicated database name.

- `scripts/verify-package.sh`

Validates NuGet contents, dependency ranges, runtime types, and minimal consumer loading on .NET 9 and .NET 10.

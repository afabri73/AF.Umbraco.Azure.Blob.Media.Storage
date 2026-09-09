# Dependency Audit

## Current Snapshot

Audit date: 2026-09-09.

Command:

```bash
dotnet list src/AF.Umbraco.Azure.Blob.Media.Storage.sln package --vulnerable --include-transitive
```

The package project compiles against the lowest supported Umbraco dependency bound, `15.0.0`. NuGet therefore reports advisories from that dependency graph on both target frameworks:

| Package | Resolved version | Highest reported severity |
|---|---:|---|
| `Umbraco.Cms.Web.Common` | 15.0.0 | Moderate |
| `MailKit` | 4.8.0 | Moderate |
| `MessagePack` | 2.5.192 | High |
| `MimeKit` | 4.8.0 | Moderate |
| `SixLabors.ImageSharp` | 3.1.5 | High |
| `System.Security.Cryptography.Xml` | 9.0.0 | High |

These packages are resolved through the supported Umbraco 15 dependency graph; they are not direct implementation dependencies added by this package. Suppressing the audit output or forcing unrelated transitive versions would hide compatibility risk, so neither is applied.

`Azure.Identity` 1.21.0 is referenced only by the test project for the opt-in Managed Identity integration test. The current NuGet audit reports no advisory for that direct test dependency.

## Compatibility Hosts

The host projects use the latest stable patch available for each supported Umbraco major at the audit date:

| Host | Umbraco CMS |
|---|---:|
| 15.x | 15.4.4 |
| 16.x | 16.5.1 |
| 17.x | 17.6.2 |
| 18.x | 18.1.1 |

Umbraco 15.4.4 and 16.5.1 still inherit published advisories. Eliminating every warning would require dropping those supported majors or overriding their dependency graphs without upstream compatibility guarantees.

## Release Decision

Before a release:

1. rerun the audit against current package sources;
2. update every compatibility host to the latest stable patch in its existing major;
3. review fixed versions and upstream Umbraco guidance for every high-severity advisory;
4. block publication if a reachable vulnerability affects this package's runtime paths;
5. update this snapshot and record the decision in the release notes.

Consumers should run the latest supported Umbraco patch for their selected major and perform their own application-level dependency audit.

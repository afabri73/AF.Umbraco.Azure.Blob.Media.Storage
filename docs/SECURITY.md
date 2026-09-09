# Security

## Secrets

Never commit:

- Azure Storage connection strings or account keys;
- HMAC signing keys;
- database credentials;
- unattended-install passwords;
- shared access signatures or identity tokens.

Use environment variables, .NET user secrets, a managed secret store, or git-ignored `appsettings.Local.json` files. Tracked configuration files must contain placeholders only.

Prefer passwordless authentication for Azure-hosted workloads. Use `DefaultAzureCredential` where its credential chain is appropriate for local development, and use an explicit `ManagedIdentityCredential` in production Azure environments. Configure the credential through the official provider's named `BlobContainerClient` factories; package startup and retention operations reuse those clients.

## Azure Permissions

Grant the minimum permissions required by the enabled behavior:

- `ValidateOnly` startup mode reads container existence and never attempts creation;
- `CreateIfMissing` startup mode may create configured containers;
- media operations read, create, update, and delete blobs;
- ImageSharp reads and writes transformed cache blobs;
- cache retention lists and deletes blobs under the effective cache prefix, manages the renewable lease on `.af-cache-retention.lock`, and stops the active sweep when lease renewal fails.

If production identities must not create containers, provision containers before deployment and select `AFUABMS:Startup:Mode=ValidateOnly`. `Storage Blob Data Reader` is sufficient only for the startup existence check; normal media, ImageSharp cache, and retention behavior requires data-plane write and delete operations. Grant `Storage Blob Data Contributor` at the narrowest practical account or container scope for the complete package workflow, unless a stricter custom role has been validated operation by operation.

The opt-in Azure integration test documented in [Testing](TESTING.md) uses only `ManagedIdentityCredential`, never creates containers, and verifies upload, download, lease, and delete access with uniquely named temporary blobs. Run it against dedicated non-production containers.

See [Authorize access to blobs using Microsoft Entra ID](https://learn.microsoft.com/en-us/azure/storage/blobs/authorize-access-azure-active-directory) and [Azure roles for Blob Storage](https://learn.microsoft.com/en-us/azure/storage/blobs/assign-azure-role-data-access).

## Diagnostic Endpoints

Smoke endpoints require `AF_SMOKE_TESTS=1` and the Development environment. They must remain disabled in staging and production because the media and image routes perform storage writes. The image route accepts only a loopback request host before issuing its internal ImageSharp checks.

## Logs

Package logs use the `[AFUABMS]` prefix. Connection strings, credentials, HMAC keys, database passwords, and response payloads containing sensitive data must never be logged.

## Dependency Review

Run the following command before every release:

```bash
dotnet list src/AF.Umbraco.Azure.Blob.Media.Storage.sln package --vulnerable --include-transitive
```

Supported older Umbraco lines can inherit advisories from their dependency graphs. Each finding must be reviewed against the validated host version and documented before publication.

See [Dependency audit](DEPENDENCY_AUDIT.md) for the current findings and release decision process.

## Reporting

Report suspected vulnerabilities privately to the repository maintainer before opening a public issue containing exploit details or secrets.

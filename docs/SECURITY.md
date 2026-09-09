# Security

## Secrets

Never commit:

- Azure Storage connection strings or account keys;
- HMAC signing keys;
- database credentials;
- unattended-install passwords;
- shared access signatures or identity tokens.

Use environment variables, .NET user secrets, a managed secret store, or git-ignored `appsettings.Local.json` files. Tracked configuration files must contain placeholders only.

## Azure Permissions

Grant the minimum permissions required by the enabled behavior:

- startup connectivity validation reads storage service properties;
- startup container assurance may create containers;
- media operations read, create, update, and delete blobs;
- cache retention lists and deletes blobs only under the effective cache prefix.

If production identities must not create containers, provision containers before deployment and review the startup validation policy before enabling the package.

## Diagnostic Endpoints

Smoke endpoints require `AF_SMOKE_TESTS=1` and the Development environment. They must remain disabled in staging and production because the upload route performs storage writes.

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

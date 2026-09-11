#!/usr/bin/env bash

set -euo pipefail

if [[ $# -ne 1 ]]; then
  echo "Usage: $0 <package.nupkg>" >&2
  exit 64
fi

package_path=$1
package_id="AF.Umbraco.Azure.Blob.Media.Storage"

if [[ ! -f "$package_path" ]]; then
  echo "Package not found: $package_path" >&2
  exit 66
fi

for command_name in dotnet unzip; do
  if ! command -v "$command_name" >/dev/null 2>&1; then
    echo "Required command is unavailable: $command_name" >&2
    exit 69
  fi
done

verification_directory=$(mktemp -d "${TMPDIR:-/tmp}/af-umbraco-azure-package.XXXXXX")
cleanup() {
  rm -rf "$verification_directory"
}
trap cleanup EXIT

archive_entries=$(unzip -Z1 "$package_path")
required_entries=(
  "$package_id.nuspec"
  "README.md"
  "Logo.jpg"
  "lib/net9.0/$package_id.dll"
  "lib/net9.0/$package_id.xml"
  "lib/net10.0/$package_id.dll"
  "lib/net10.0/$package_id.xml"
)

for required_entry in "${required_entries[@]}"; do
  if ! grep -Fxq "$required_entry" <<<"$archive_entries"; then
    echo "Required package entry is missing: $required_entry" >&2
    exit 1
  fi
done

nuspec_content=$(unzip -p "$package_path" "$package_id.nuspec")
package_version=$(sed -n 's:.*<version>\([^<]*\)</version>.*:\1:p' <<<"$nuspec_content" | head -1)
if [[ -z "$package_version" ]]; then
  echo "The package version could not be read from the nuspec." >&2
  exit 1
fi

if ! grep -Fq "<id>$package_id</id>" <<<"$nuspec_content"; then
  echo "The nuspec package ID is invalid." >&2
  exit 1
fi

for dependency_id in \
  "Umbraco.StorageProviders.AzureBlob" \
  "Umbraco.StorageProviders.AzureBlob.ImageSharp"; do
  expected_dependency="<dependency id=\"$dependency_id\" version=\"[15.0.0, 19.0.0)\""
  if ! grep -Fq "$expected_dependency" <<<"$nuspec_content"; then
    echo "Expected dependency range is missing for $dependency_id." >&2
    exit 1
  fi
done

# Umbraco.Cms.Web.Common must stay out of the declared dependencies: both storage providers already
# require it, so declaring it again would make the package own an advisory it cannot remediate.
if grep -Fq "<dependency id=\"Umbraco.Cms.Web.Common\"" <<<"$nuspec_content"; then
  echo "Umbraco.Cms.Web.Common must not be declared as a direct package dependency." >&2
  exit 1
fi

package_directory=$(cd "$(dirname "$package_path")" && pwd)
consumer_project="$verification_directory/PackageConsumer.csproj"
consumer_program="$verification_directory/Program.cs"
nuget_configuration="$verification_directory/NuGet.Config"

cat >"$consumer_project" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFrameworks>net9.0;net10.0</TargetFrameworks>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <NoWarn>NU1902;NU1903</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="$package_id" Version="$package_version" />
  </ItemGroup>
</Project>
EOF

cat >"$consumer_program" <<'EOF'
using AF.Umbraco.Azure.Blob.Media.Storage.Composers;

var packageAssembly = typeof(AzureBlobComposer).Assembly;
string[] requiredRuntimeTypes =
[
    "AF.Umbraco.Azure.Blob.Media.Storage.Bootstrap.AzureBlobRetentionLeaseCoordinator",
    "AF.Umbraco.Azure.Blob.Media.Storage.Bootstrap.AzureBlobStartupConnectivityHostedService",
    "AF.Umbraco.Azure.Blob.Media.Storage.Configuration.AzureBlobStartupMode"
];

foreach (string requiredRuntimeType in requiredRuntimeTypes)
{
    if (packageAssembly.GetType(requiredRuntimeType, throwOnError: false) is null)
    {
        throw new InvalidOperationException($"Required runtime type is missing: {requiredRuntimeType}");
    }
}

// Diagnostic smoke support lives in its own project and must never be published: the package ships
// runtime code only, and its public surface is the composer alone.
string[] forbiddenRuntimeTypes =
[
    "AF.Umbraco.Azure.Blob.Media.Storage.Middlewares.AzureBlobSmokeTestsMiddleware",
    "AF.Umbraco.Azure.Blob.Media.Storage.SmokeTests.AzureBlobSmokeTestsMiddleware"
];

foreach (string forbiddenRuntimeType in forbiddenRuntimeTypes)
{
    if (packageAssembly.GetType(forbiddenRuntimeType, throwOnError: false) is not null)
    {
        throw new InvalidOperationException($"Diagnostic type must not be published: {forbiddenRuntimeType}");
    }
}
EOF

cat >"$nuget_configuration" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local-package" value="$package_directory" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" />
  </packageSources>
</configuration>
EOF

# Restore into a throwaway packages folder. The global NuGet cache can already hold a package with
# the same version from an earlier pack, and restoring into it would verify that stale copy instead
# of the artifact under test.
consumer_packages="$verification_directory/packages"

dotnet restore "$consumer_project" \
  --configfile "$nuget_configuration" \
  --packages "$consumer_packages" \
  --verbosity quiet
dotnet build "$consumer_project" --configuration Release --no-restore --verbosity quiet
dotnet run --project "$consumer_project" --configuration Release --framework net9.0 --no-build
dotnet run --project "$consumer_project" --configuration Release --framework net10.0 --no-build

echo "Package verification passed for $package_id $package_version."

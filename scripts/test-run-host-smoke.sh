#!/usr/bin/env bash
set -euo pipefail

repository_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
smoke_script="$repository_root/scripts/run-host-smoke.sh"

test_cases=(
  "15|net9.0|5055|umbraco15|UMBRACO_15_FOR_PACKAGES"
  "16|net9.0|5056|umbraco16|UMBRACO_16_FOR_PACKAGES"
  "17|net10.0|5057|umbraco17|UMBRACO_17_FOR_PACKAGES"
  "18|net10.0|5058|umbraco18|UMBRACO_18_FOR_PACKAGES"
)

for test_case in "${test_cases[@]}"; do
  IFS="|" read -r major tfm port container_base expected_database_name <<< "$test_case"
  project_path="$repository_root/src/Umbraco.Cms.${major}.x/Umbraco.Cms.${major}.x.csproj"

  if output="$(
    env -u UMBRACO_DB_DSN \
      AZURE_BLOB_CONNECTION_STRING="UseDevelopmentStorage=true" \
      UMBRACO_UNATTENDED_PASSWORD="smoke-test-password" \
      "$smoke_script" "$project_path" "$tfm" "$port" "$container_base" 2>&1
  )"; then
    echo "Expected the Umbraco ${major} smoke script to reject a missing database DSN." >&2
    exit 1
  fi

  expected_message="Set UMBRACO_DB_DSN with a valid SQL connection string for Umbraco ${major}. Use the dedicated database '${expected_database_name}' or another database used only by that major."
  if [[ "$output" != "$expected_message" ]]; then
    echo "Unexpected database guidance for the Umbraco ${major} smoke host." >&2
    echo "Expected: $expected_message" >&2
    echo "Actual: $output" >&2
    exit 1
  fi
done

echo "Smoke database isolation validation passed for Umbraco 15, 16, 17, and 18."

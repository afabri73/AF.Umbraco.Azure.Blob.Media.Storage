#!/usr/bin/env bash
set -euo pipefail

if [[ $# -ne 4 ]]; then
  echo "Usage: $0 <project_path> <tfm> <port> <container_base>" >&2
  exit 1
fi

project_path="$1"
tfm="$2"
port="$3"
container_base="$4"
project_dir="$(dirname "$project_path")"
local_settings="$project_dir/appsettings.Local.json"
log_file="$project_dir/smoke-${tfm}.log"
pid_file="$project_dir/smoke-${tfm}.pid"
project_name="$(basename "$project_dir")"

case "$project_name" in
  Umbraco.Cms.15.x)
    umbraco_major="15"
    recommended_database_name="UMBRACO_15_FOR_PACKAGES"
    ;;
  Umbraco.Cms.16.x)
    umbraco_major="16"
    recommended_database_name="UMBRACO_16_FOR_PACKAGES"
    ;;
  Umbraco.Cms.17.x)
    umbraco_major="17"
    recommended_database_name="UMBRACO_17_FOR_PACKAGES"
    ;;
  Umbraco.Cms.18.x)
    umbraco_major="18"
    recommended_database_name="UMBRACO_18_FOR_PACKAGES"
    ;;
  *)
    echo "Unsupported smoke host project directory '$project_name'." >&2
    exit 1
    ;;
esac

default_azurite_cs="DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=YOUR-AZURITE-ACCOUNT-KEY;BlobEndpoint=http://127.0.0.1:10000/devstoreaccount1;"
connection_string="${AZURE_BLOB_CONNECTION_STRING:-$default_azurite_cs}"
db_dsn="${UMBRACO_DB_DSN:-}"
db_provider="${UMBRACO_DB_PROVIDER:-Microsoft.Data.SqlClient}"
default_unattended_password="YOUR-UNATTENDED-PASSWORD"
unattended_password="${UMBRACO_UNATTENDED_PASSWORD:-$default_unattended_password}"
hmac_secret_key="${UMBRACO_HMAC_SECRET_KEY:-}"
local_settings_backup=""
local_settings_existed=false

if [[ "$connection_string" == *"YOUR-AZURITE-ACCOUNT-KEY"* ]]; then
  echo "Set AZURE_BLOB_CONNECTION_STRING with a valid Azure Blob or Azurite key before running smoke tests." >&2
  exit 1
fi

if [[ -z "$db_dsn" || "$db_dsn" == *"YOUR-SQL-PASSWORD"* ]]; then
  echo "Set UMBRACO_DB_DSN with a valid SQL connection string for Umbraco ${umbraco_major}. Use the dedicated database '${recommended_database_name}' or another database used only by that major." >&2
  exit 1
fi

if [[ "$unattended_password" == "YOUR-UNATTENDED-PASSWORD" ]]; then
  echo "Set UMBRACO_UNATTENDED_PASSWORD before running smoke tests." >&2
  exit 1
fi

if [[ "$project_path" == *"/Umbraco.Cms.18.x/"* && -z "$hmac_secret_key" ]]; then
  echo "Set UMBRACO_HMAC_SECRET_KEY before running the Umbraco 18 smoke host." >&2
  exit 1
fi

for required_command in curl dotnet jq; do
  if ! command -v "$required_command" >/dev/null 2>&1; then
    echo "Required command '$required_command' is not available." >&2
    exit 1
  fi
done

if [[ -f "$local_settings" ]]; then
  local_settings_backup="$(mktemp)"
  cp "$local_settings" "$local_settings_backup"
  local_settings_existed=true
fi

cleanup() {
  if [[ -f "$pid_file" ]]; then
    pid="$(cat "$pid_file")"
    if kill -0 "$pid" 2>/dev/null; then
      kill "$pid" || true
      wait "$pid" 2>/dev/null || true
    fi
    rm -f "$pid_file"
  fi

  if [[ "$local_settings_existed" == true ]]; then
    cp "$local_settings_backup" "$local_settings"
    rm -f "$local_settings_backup"
  else
    rm -f "$local_settings"
  fi
}

trap cleanup EXIT

# UpgradeUnattended is written explicitly as false rather than left to the Umbraco default:
# appsettings.Local.json only overrides the keys it declares, so an enabled value reintroduced in
# any lower configuration layer would otherwise survive. An enabled value would let a smoke run
# apply forward-only schema and content migrations to whichever database UMBRACO_DB_DSN points at,
# without confirmation and without a backup.
jq -n \
  --arg dbDsn "$db_dsn" \
  --arg dbProvider "$db_provider" \
  --arg unattendedPassword "$unattended_password" \
  --arg hmacSecretKey "$hmac_secret_key" \
  --arg connectionString "$connection_string" \
  --arg mediaContainer "${container_base}-media" \
  --arg cacheContainer "${container_base}-cache" \
  '{
    ConnectionStrings: {
      umbracoDbDSN: $dbDsn,
      umbracoDbDSN_ProviderName: $dbProvider
    },
    AFUABMS: {
      Startup: {
        Mode: "CreateIfMissing"
      }
    },
    Umbraco: {
      CMS: {
        Imaging: {
          HMACSecretKey: $hmacSecretKey
        },
        Unattended: {
          InstallUnattended: true,
          UpgradeUnattended: false,
          UnattendedUserName: "smoke-admin",
          UnattendedUserEmail: "smoke@example.local",
          UnattendedUserPassword: $unattendedPassword
        }
      },
      Storage: {
        AzureBlob: {
          Media: {
            ConnectionString: $connectionString,
            ContainerName: $mediaContainer
          },
          ImageSharp: {
            ConnectionString: $connectionString,
            ContainerName: $cacheContainer
          }
        }
      }
    }
  }' > "$local_settings"

AF_SMOKE_TESTS=1 \
ASPNETCORE_ENVIRONMENT=Development \
  dotnet run --project "$project_path" -c Release -f "$tfm" --no-build --urls "http://127.0.0.1:${port}" > "$log_file" 2>&1 &

echo $! > "$pid_file"

echo "Waiting for host on port ${port}..."
for _ in $(seq 1 180); do
  if curl -fsS "http://127.0.0.1:${port}/smoke/health" 2>/dev/null | grep -Fq '"runtimeLevel":"Run"'; then
    break
  fi
  sleep 1
done

health_response="$(curl -fsS "http://127.0.0.1:${port}/smoke/health" 2>/dev/null || true)"

# Liveness alone is not enough. The smoke routes answer from the pre-pipeline filter, so they stay
# reachable while Umbraco is stopped in a failed boot and every Umbraco request returns 500. Require
# the running runtime level explicitly, so a host started against a database belonging to another
# major is reported as a failure instead of passing the first three checks.
if [[ -z "$health_response" ]]; then
  echo "Host is not listening for ${project_path} (${tfm})." >&2
  cat "$log_file" >&2 || true
  exit 1
fi

echo "$health_response"

if [[ "$health_response" != *'"runtimeLevel":"Run"'* ]]; then
  echo "Umbraco did not reach the running runtime level for ${project_path} (${tfm})." >&2
  echo "Health response: $health_response" >&2
  cat "$log_file" >&2 || true
  exit 1
fi

debug_response="$(curl -fsS "http://127.0.0.1:${port}/smoke/debug-test")"
echo "$debug_response"

if [[ "$debug_response" != *'"status":"ok"'* ]]; then
  echo "Debug smoke test failed: unexpected response." >&2
  cat "$log_file" >&2 || true
  exit 1
fi

response="$(curl -fsS -X POST "http://127.0.0.1:${port}/smoke/media-upload")"
echo "$response"

if [[ "$response" != *'"exists":true'* || "$response" != *'"content":"smoke-overwrite"'* ]]; then
  echo "Media upload smoke test failed: unexpected response." >&2
  cat "$log_file" >&2 || true
  exit 1
fi

transformation_response="$(curl -fsS -X POST "http://127.0.0.1:${port}/smoke/image-transform")"
echo "$transformation_response"

if [[ "$transformation_response" != *'"transformations":4'* || "$transformation_response" != *'"missingStatus":404'* ]]; then
  echo "Image transformation smoke test failed: unexpected response." >&2
  cat "$log_file" >&2 || true
  exit 1
fi

echo "Smoke test passed for ${project_path} (${tfm})."

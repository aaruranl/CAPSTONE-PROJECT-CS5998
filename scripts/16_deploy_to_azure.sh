#!/usr/bin/env bash
# Deploy the scoring API or the dashboard to Azure App Service with its publish profile.
#
#     scripts/16_deploy_to_azure.sh api        capstone-api.PublishSettings
#     scripts/16_deploy_to_azure.sh dashboard  capstone-dashboard.PublishSettings
#
# The publish profile is downloaded from the Azure portal (the app's Overview -> Download
# publish profile). It holds a deployment password, so it is git-ignored and the password is
# never put on the command line.
#
# Only what the app needs is uploaded, with its own small requirements file renamed to
# requirements.txt, and hosting.json: the values written out by hand (database URL, API key,
# API address). hosting.json is git-ignored; the apps read it on Azure only (src/store.py).
# A .deployment file tells Azure to install the packages itself. No app settings are needed
# in the portal. See docs/12_hosting.md.
set -euo pipefail
cd "$(dirname "$0")/.."

what="${1:-}"
settings="${2:-}"
if [[ "$what" != "api" && "$what" != "dashboard" ]] || [[ ! -f "$settings" ]]; then
  echo "usage: $0 api|dashboard <file>.PublishSettings" >&2
  exit 1
fi
if [[ ! -f hosting.json ]]; then
  echo "No hosting.json: copy hosting.example.json to hosting.json and fill it in." >&2
  exit 1
fi
if [[ "$what" == "dashboard" ]] && ! python3 -c "import json, sys; sys.exit(not json.load(open('hosting.json')).get('API_URL'))"; then
  echo "hosting.json has no API_URL: the dashboard would not find the scoring API." >&2
  exit 1
fi

# ---- 1. the files this app needs
stage=$(mktemp -d)
trap 'rm -rf "$stage"' EXIT
mkdir -p "$stage/app"
copy() { rsync -aR --exclude "__pycache__" --exclude ".DS_Store" "$@" "$stage/app/"; }
copy src reports/results/results.csv hosting.json
printf '[config]\nSCM_DO_BUILD_DURING_DEPLOYMENT=true\n' > "$stage/app/.deployment"  # Azure installs requirements.txt
if [[ "$what" == "api" ]]; then
  copy data/processed/demo/parser.pkl data/processed/demo/templates.csv  # the demo app's frozen parser
  cp requirements-api.txt "$stage/app/requirements.txt"
else
  copy dashboard .streamlit data/processed/hdfs/sequences.parquet data/processed/bgl/sequences.parquet  # labels
  cp requirements-dashboard.txt "$stage/app/requirements.txt"
fi
(cd "$stage/app" && zip -qr "$stage/app.zip" .)
echo "Package for the $what: $(du -h "$stage/app.zip" | cut -f1)"

# ---- 2. where to, and the password, from the publish profile
profile='//publishProfile[@publishMethod="ZipDeploy"]'
scm=$(xmllint --xpath "string($profile/@publishUrl)" "$settings" | sed 's/:443$//')
site=$(xmllint --xpath "string($profile/@destinationAppUrl)" "$settings")
user=$(xmllint --xpath "string($profile/@userName)" "$settings")
password=$(xmllint --xpath "string($profile/@userPWD)" "$settings")
if [[ -z "$password" ]]; then
  echo "$settings has no Zip Deploy password: enable Basic authentication for the app and download it again." >&2
  exit 1
fi
kudu() { curl -sS --fail-with-body -K <(printf 'user = "%s:%s"\n' "$user" "$password") "$@"; }

# ---- 3. upload, then wait while Azure installs the packages and starts the app
echo "Uploading to $scm ..."
kudu -X POST -H "Content-Type: application/zip" --data-binary @"$stage/app.zip" \
     "https://$scm/api/zipdeploy?isAsync=true" > /dev/null
for _ in $(seq 1 180); do  # at most 30 minutes
  sleep 10
  state=$(kudu "https://$scm/api/deployments/latest" | python3 -c \
          "import sys, json; d = json.load(sys.stdin); print(d.get('status'), d.get('progress') or d.get('status_text') or '')")
  echo "  ${state#* }"
  case "${state%% *}" in
    4) echo "Deployed: $site"; exit 0 ;;
    3) echo "Deployment FAILED. Its log: https://$scm/api/deployments/latest/log" >&2; exit 1 ;;
  esac
done
echo "Still not finished after 30 minutes: see https://$scm/api/deployments/latest/log" >&2
exit 1

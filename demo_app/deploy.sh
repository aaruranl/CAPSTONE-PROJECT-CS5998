#!/usr/bin/env bash
# Deploy the demo app to Azure App Service with its publish profile.
#
#     cd demo_app && ./deploy.sh                          # uses the *.PublishSettings file in demo_app/
#     ./deploy.sh ~/Downloads/capstone.PublishSettings    # or name the file
#
# Where and how: OrderApi/Properties/PublishProfiles/Azure.pubxml (Zip Deploy).
# The password comes from the publish profile downloaded from the Azure portal
# (Overview -> Download publish profile). That file is git-ignored; the password is
# never written into the project or onto the command line.
set -euo pipefail
cd "$(dirname "$0")"

settings="${1:-$(ls ./*.PublishSettings 2>/dev/null | head -1 || true)}"
if [ ! -f "$settings" ]; then
  echo "No publish profile. Download it from the Azure portal (Overview -> Download publish profile) into demo_app/." >&2
  exit 1
fi

Password=$(xmllint --xpath 'string(//publishProfile[@publishMethod="ZipDeploy"]/@userPWD)' "$settings")
if [ -z "$Password" ]; then
  echo "$settings has no Zip Deploy password: enable Basic authentication for the app and download it again." >&2
  exit 1
fi
export Password  # MSBuild reads environment variables as properties: this is $(Password)

dotnet publish OrderApi -p:PublishProfile=Azure

#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/../.."
sha256sum scripts/cloud/install.sh scripts/cloud/inputs.sh web/package{,-lock}.json api/dotnet-tools.json api/LifeUp.slnx api/{src,tests}/*/*.csproj | sha256sum

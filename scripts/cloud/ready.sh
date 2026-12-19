#!/usr/bin/env bash
# Single entry point for new and resumed LifeUp cloud sessions.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/../.."
setup=/workspace/.setup
if [[ ! -s "$setup/lifeup.root" || "$(cat "$setup/lifeup.root")" != "$PWD" ||
      ! -s "$setup/env.sh" || ! -s "$setup/start.sh" || ! -s "$setup/lifeup.password" ||
      ! -x web/node_modules/.bin/vite || ! -x /workspace/.dotnet/dotnet ||
      ! -s "$setup/lifeup.inputs" || "$(cat "$setup/lifeup.inputs")" != "$(bash scripts/cloud/inputs.sh)" ]]; then
  bash scripts/cloud/install.sh
else
  source "$setup/env.sh"
  dotnet build api/src/LifeUp.Api --no-restore -m:4
fi
bash "$setup/start.sh"

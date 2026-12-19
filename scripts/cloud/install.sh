#!/usr/bin/env bash
set -euo pipefail
umask 077
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd -P)
cd "$root"
test -f api/LifeUp.slnx && test -f web/package-lock.json || { echo '请从 LifeUp 仓库运行安装脚本' >&2; exit 1; }
for tool in node npm docker curl openssl flock; do command -v "$tool" >/dev/null; done
node -e 'if (+process.versions.node.split(".")[0] < 22) throw Error("Use Node.js 24")'
docker info >/dev/null
mkdir -p /workspace/.setup/logs
cd /workspace/.setup
exec 9>lifeup.lock
flock -w 180 9
trap 'flock -u 9' EXIT
printf '%s\n' "$root" > lifeup.root
if [[ ! -s lifeup.password ]]; then
  if [[ -d /workspace/.lifeup/pgdata ]]; then
    echo "已有数据库，请先恢复配套的 .setup/lifeup.password" >&2
    exit 1
  fi
  openssl rand -hex 24 > lifeup.password
fi
cat > env.sh <<'ENV'
export DOTNET_ROOT=/workspace/.dotnet
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_HOME=/workspace/.dotnet-home
export NUGET_PACKAGES=/workspace/.nuget/packages
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export LIFEUP_API_PROXY=http://127.0.0.1:5069
export QuoteRefreshScheduler__Enabled=false
export PlanScheduler__Enabled=false
pg_password=$(cat /workspace/.setup/lifeup.password)
export ConnectionStrings__Default="Host=127.0.0.1;Port=5432;Database=lifeup;Username=lifeup;Password=$pg_password"
export LIFEUP_TEST_CONNECTION="Host=127.0.0.1;Port=5432;Database=postgres;Username=lifeup;Password=$pg_password"
unset pg_password
ENV
cat > start.sh <<'START'
#!/usr/bin/env bash
set -euo pipefail
umask 077
setup=/workspace/.setup
cd "$(cat "$setup/lifeup.root")"
source "$setup/env.sh"
exec 9>"$setup/lifeup.lock"
flock -w 180 9
trap 'flock -u 9' EXIT
db=lifeup-postgres
if docker container inspect "$db" >/dev/null 2>&1; then
  [[ $(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/var/lib/postgresql/data"}}{{.Source}}{{end}}{{end}}' "$db") == /workspace/.lifeup/pgdata ]] || { echo "数据库挂载路径不匹配" >&2; exit 1; }
  if [[ $(docker inspect -f '{{.State.Running}}' "$db") != true ]]; then
    docker start "$db" >/dev/null
  fi
else
  POSTGRES_PASSWORD=$(cat "$setup/lifeup.password") docker run -d --name "$db" \
    -p 127.0.0.1:5432:5432 -e POSTGRES_DB=lifeup -e POSTGRES_USER=lifeup -e POSTGRES_PASSWORD \
    -v /workspace/.lifeup/pgdata:/var/lib/postgresql/data "$(cat "$setup/postgres.image")" >/dev/null
fi
for attempt in {1..60}; do
  if docker exec "$db" pg_isready -h 127.0.0.1 -U lifeup -d lifeup >/dev/null; then break; fi
  sleep 1
done
docker exec "$db" pg_isready -h 127.0.0.1 -U lifeup -d lifeup
(cd api && dotnet ef database update --project src/LifeUp.Infrastructure --startup-project src/LifeUp.Api --no-build)
healthy() {
  curl --max-time 3 -fs "$1/api/health" | grep -Eq '"status"[[:space:]]*:[[:space:]]*"ok"'
}
wait_for_service() {
  for attempt in {1..60}; do
    if healthy "$1"; then return; fi
    sleep 1
  done
  echo "启动失败，请检查 $setup/logs/$2.log" >&2
  exit 1
}
if ! healthy "$LIFEUP_API_PROXY"; then
  nohup dotnet run --project api/src/LifeUp.Api --no-build --no-launch-profile --urls "$LIFEUP_API_PROXY" \
    9>&- >"$setup/logs/api.log" 2>&1 </dev/null &
fi
wait_for_service "$LIFEUP_API_PROXY" api
cd web
unset ConnectionStrings__Default LIFEUP_TEST_CONNECTION
if ! healthy http://127.0.0.1:5173; then
  nohup npm run dev -- --host 127.0.0.1 --port 5173 --strictPort \
    9>&- >"$setup/logs/web.log" 2>&1 </dev/null &
fi
wait_for_service http://127.0.0.1:5173 web
curl -fsS --max-time 5 http://127.0.0.1:5173/ | grep -q '<title>LifeUp</title>'
echo 'LifeUp ready'
START
bash -n start.sh
source ./env.sh
image=postgres:16@sha256:9e2cf6287f25c3151f4c9421ccce2b17f3e60061c111a29165e0d2cdd9ff0a97
docker image inspect "$image" >/dev/null 2>&1 || docker pull "$image"
echo "$image" > postgres.image
if ! dotnet --list-sdks 2>/dev/null | grep -q '^10.0.403 '; then
  curl --retry 3 -fsSL https://dot.net/v1/dotnet-install.sh -o dotnet-install.sh
  bash dotnet-install.sh --version 10.0.403 --install-dir "$DOTNET_ROOT" --azure-feed https://builds.dotnet.microsoft.com/dotnet
fi
cd "$root"
(cd web && npm ci --prefer-offline --cache /workspace/.npm --no-audit --no-fund)
dotnet restore api/LifeUp.slnx
dotnet tool restore --tool-manifest api/dotnet-tools.json
dotnet build api/LifeUp.slnx --no-restore -m:4
bash scripts/cloud/inputs.sh > /workspace/.setup/lifeup.inputs

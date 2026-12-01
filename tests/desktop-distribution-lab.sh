#!/usr/bin/env bash
# Disposable native Linux fixture controlled over stdin by final-desktop-download.py.
set -euo pipefail
umask 077
[[ $(id -u) == 0 && $# == 3 && $3 =~ ^[0-9]{4,5}$ ]]
publish=$(realpath -e "$1")
setup=$(realpath -e "$2")
port=$3
name=AdminCore-Desktop-2.1.0-win-x64-Setup.exe
[[ -f "$publish/AdminCore.Server.dll" && $(basename "$setup") == "$name" ]]
fixture=$(mktemp -d /tmp/ac-download-XXXXXXXX)
cluster="acdownload_${fixture##*-}"
pg=$(pg_lsclusters -h | awk 'NR==1 {print $1}')
pid=
created=
stop_api() {
  if [[ -n $pid ]]; then
    kill -TERM "$pid" 2>/dev/null || true
    wait "$pid" || true
    pid=
  fi
}
cleanup() {
  stop_api
  if [[ -n $created ]]; then pg_dropcluster "$pg" "$cluster" --stop >&2; fi
  rm -rf -- "$fixture"
}
trap cleanup EXIT
read -r operator_password
pg_createcluster "$pg" "$cluster" --start >&2
created=1
pgport=$(pg_lsclusters -h | awk -v c="$cluster" '$2==c {print $3}')
psql=(runuser -u postgres -- psql -Xq -v ON_ERROR_STOP=1 -p "$pgport" -d postgres)
"${psql[@]}" < "$(dirname "$0")/../deployment/db/setup.sql" >&2
secret=$(openssl rand -hex 24)
printf "ALTER ROLE admincore PASSWORD '%s'; ALTER ROLE admincore_provisioner PASSWORD '%s';\n" "$secret" "$secret" | "${psql[@]}" >&2
export AdminCore__CoreConnection="Host=127.0.0.1;Port=$pgport;Database=admincore;Username=admincore;Password=$secret"
export AdminCore__ProvisionerConnection="Host=127.0.0.1;Port=$pgport;Database=postgres;Username=admincore_provisioner;Password=$secret"
export AdminCore__ModuleRoot="$fixture/modules" AdminCore__DesktopDistribution="$fixture/download" ASPNETCORE_URLS="http://127.0.0.1:$port"
mkdir "$fixture/modules" "$fixture/download"
chown nobody:nogroup "$fixture" "$fixture/modules" "$fixture/download"
app=(setpriv --reuid=nobody --regid=nogroup --clear-groups -- dotnet "$publish/AdminCore.Server.dll")
cd "$publish"
printf '%s\n' "$operator_password" | "${app[@]}" create-admin operator >&2
unset operator_password
echo initialized
while read -r state; do
  stop_api
  case "$state" in
    absent) ;;
    corrupt)
      install -o nobody -g nogroup -m 400 "$setup" "$fixture/download/$name"
      printf '%064d\n' 0 > "$fixture/download/$name.sha256"
      chown nobody:nogroup "$fixture/download/$name.sha256"
      ;;
    valid)
      sha256sum "$setup" | cut -d ' ' -f1 > "$fixture/download/$name.sha256"
      printf 'private staging marker\n' > "$fixture/download/private-staging-marker.txt"
      ;;
    done) break ;;
    *) exit 2 ;;
  esac
  "${app[@]}" </dev/null > "$fixture/server.log" 2>&1 &
  pid=$!
  for _ in {1..150}; do
    curl -fsS --max-time 1 "$ASPNETCORE_URLS/healthz" >/dev/null 2>&1 && break
    kill -0 "$pid" || { echo "Server exited during startup" >&2; exit 1; }
    sleep .2
  done
  curl -fsS --max-time 2 "$ASPNETCORE_URLS/healthz" >/dev/null
  echo "ready $state"
done

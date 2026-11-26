#!/usr/bin/env bash
# Run a private acceptance restore in the foreground on loopback, as the service user.
set -euo pipefail
if [[ $# != 4 || $(id -u) != 0 ]]; then
  echo "Usage: sudo bash run-restored-server.sh <publish-dir> <restore-dir> <cluster-name> <http-port>" >&2
  exit 2
fi
publish=$(realpath -e "$1")
restore=$(realpath -e "$2")
cluster=$3
http=$4
[[ $cluster =~ ^ac_rc[23]_[a-z0-9_]+$ && $http =~ ^[0-9]{4,5}$ && $http -le 65535 ]]
[[ -f "$publish/AdminCore.Server.dll" && -f "$restore/installed-count.txt" && -d "$restore/shared/modules" ]]
read -r pg name port status _ < <(pg_lsclusters -h | awk -v c="$cluster" '$2==c')
[[ $name == "$cluster" && $port =~ ^[0-9]+$ ]]
if [[ $status != online ]]; then pg_ctlcluster "$pg" "$cluster" start; fi
cd "$publish"
export ASPNETCORE_URLS="http://127.0.0.1:$http"
export AdminCore__CoreConnection="Host=/var/run/postgresql;Port=$port;Database=admincore;Username=admincore"
export AdminCore__ProvisionerConnection="Host=/var/run/postgresql;Port=$port;Database=postgres;Username=admincore_provisioner"
export AdminCore__ModuleRoot="$restore/shared/modules"
exec runuser -u admincore -- dotnet "$publish/AdminCore.Server.dll"

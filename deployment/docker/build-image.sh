#!/usr/bin/env bash
set -euo pipefail
[[ $# == 2 && $2 =~ ^[0-9a-f]{40}$ ]] || { echo 'Usage: build-image.sh LINUX_PUBLISH_DIR SOURCE_COMMIT' >&2; exit 2; }
base=$(cd "$(dirname "$0")" && pwd)
publish=$(realpath -e "$1")
ctx=$(mktemp -d)
trap 'rm -r -- "$ctx"' EXIT
mkdir "$ctx/publish"
for file in AdminCore.{Server,Kernel,Contracts}.dll AdminCore.Server.{runtimeconfig,deps}.json Npgsql.dll; do
    cp "$publish/$file" "$ctx/publish/"
done
test -s "$publish/wwwroot/index.html"
test -s "$publish/wwwroot/app.js"
cp -R "$publish/wwwroot" "$ctx/publish/"
cp "$base/"{Dockerfile,server-entry.sh,server-health.sh} "$ctx/"
# Only the published UI and named runtime files are sent to the build engine.
docker build --platform linux/amd64 --label "org.opencontainers.image.source=https://github.com/DesStalker/AdminCore" \
    --build-arg "REVISION=$2" --tag admincore/server:2.1.0 "$ctx"

#!/usr/bin/env bash
# Release packaging on the build host. The target server only loads the resulting kit.
set -euo pipefail
[[ $# == 3 ]] || { echo 'Usage: build-kit.sh FINAL_ARTIFACT_DIR SERVER_SOURCE_COMMIT OUTPUT.tar.gz' >&2; exit 2; }
here=$(cd "$(dirname "$0")" && pwd)
artifacts=$(realpath -e "$1")
revision=$2
[[ $revision =~ ^[a-f0-9]{40}$ && $(docker image inspect -f '{{index .Config.Labels "org.opencontainers.image.revision"}}' admincore/server:2.1.0) == "$revision" ]]
output=$(realpath -m "$3")
stage=$(mktemp -d)
tmp=$(mktemp "$output.partial.XXXXXX")
trap 'rm -rf -- "$stage"; rm -f -- "$tmp"' EXIT
kit=$stage/admincore-2.1.0
install -d "$kit"/{db,docker/downloads,images,modules}
install -m 0644 "$here"/{compose.yaml,compose.proxy.yaml,Caddyfile,example.env} "$kit/docker/"
install -m 0755 "$here"/{init-db.sh,acctl} "$kit/docker/"
install -m 0644 "$here/../db/setup.sql" "$kit/db/"
install -m 0644 "$here/README.md" "$kit/README.md"
for module in Notes-1.2.1 Tasks-1.4.1 Printers-2.4.0 Notifications-1.0.1; do
    install -m 0644 "$artifacts/modules/$module.acmod" "$kit/modules/"
done
name=AdminCore-Desktop-2.1.0-win-x64-Setup.exe
install -m 0644 "$artifacts/$name" "$kit/docker/downloads/$name"
sha256sum "$kit/docker/downloads/$name" | cut -d' ' -f1 > "$kit/docker/downloads/$name.sha256"
# Save the actual tested local image, retaining its versioned tag.
docker save -o "$kit/images/AdminCore-Server-2.1.0.tar" admincore/server:2.1.0
(
    cd "$kit"
    find . -type f ! -name SHA256SUMS.txt -print0 | LC_ALL=C sort -z | xargs -0 sha256sum > SHA256SUMS.txt
)
tar -czf "$tmp" -C "$stage" admincore-2.1.0
mv -f -- "$tmp" "$output"
sha256sum "$output"

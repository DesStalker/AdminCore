#!/usr/bin/env bash
# Run as root with an extracted publish directory and a new release identifier.
set -euo pipefail
source_dir=$(realpath "$1")
release=$2
[[ "$release" =~ ^[A-Za-z0-9._-]+$ && "$release" != "." && "$release" != ".." ]]
base=/srv/admincore
dest=$base/releases/$release
test -f "$source_dir/AdminCore.Server.dll"
test -f "$source_dir/wwwroot/index.html"
test ! -e "$dest"
install -d -m 0750 -g admincore "$dest"
cp -a "$source_dir/." "$dest/"
chown -R root:admincore "$dest"
chmod -R u=rwX,g=rX,o= "$dest"
old=$(readlink -f "$base/current" || true)
ln -s "$dest" "$base/.next-$release"
mv -Tf "$base/.next-$release" "$base/current"
if systemctl restart admincore && curl --retry 12 --retry-connrefused --retry-delay 1 -fsS http://127.0.0.1:5081/healthz; then
    systemctl enable admincore
elif [[ -n "$old" && -d "$old" && "$old" != "$base/current" ]]; then
    ln -s "$old" "$base/.rollback-$release"
    mv -Tf "$base/.rollback-$release" "$base/current"
    systemctl restart admincore
    exit 1
else
    exit 1
fi

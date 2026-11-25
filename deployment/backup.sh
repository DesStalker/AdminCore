#!/usr/bin/env bash
# Run as root on the dedicated instance. The caller copies the private archive off host.
set -euo pipefail
umask 077
dest=$(realpath -m "$1")
test ! -e "$dest"
work=$(mktemp -d)
running=0
cleanup() {
    if ((running)); then systemctl start admincore; fi
    rm -rf -- "$work"
}
trap cleanup EXIT
if systemctl is-active --quiet admincore; then
    running=1
    systemctl stop admincore
fi
runuser -u postgres -- pg_dumpall --quote-all-identifiers > "$work/cluster.sql"
tar czf "$work/shared.tar.gz" -C /srv/admincore shared
readlink /srv/admincore/current > "$work/release.txt"
tar czf "$dest.partial" -C "$work" cluster.sql shared.tar.gz release.txt
mv -T "$dest.partial" "$dest"

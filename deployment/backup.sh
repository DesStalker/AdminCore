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
# pg_dumpall skips databases whose ALLOW_CONNECTIONS flag is false. Only
# begin a cluster dump after the stopped kernel has a settled installation set.
runuser -u postgres -- psql -Xq -v ON_ERROR_STOP=1 -d admincore <<'CHECK_BACKUP'
DO $check$
DECLARE upgrading boolean;
BEGIN
    IF to_regclass('public.ac_upgrades') IS NOT NULL THEN
        EXECUTE 'SELECT EXISTS (SELECT FROM public.ac_upgrades)' INTO upgrading;
        IF upgrading THEN RAISE EXCEPTION 'Pending module upgrade. Complete kernel recovery before backup.'; END IF;
    END IF;
    IF EXISTS (SELECT FROM pg_database WHERE datname ~ '^ac(stage|prev)_[0-9a-f]{32}$') THEN
        RAISE EXCEPTION 'Transient module database found. Complete kernel recovery before backup.';
    END IF;
    IF to_regclass('public.ac_installations') IS NOT NULL THEN
        IF EXISTS (SELECT FROM public.ac_installations WHERE preparing) THEN
            RAISE EXCEPTION 'Pending module installation or deletion. Complete kernel recovery before backup.';
        END IF;
        IF EXISTS (
            SELECT FROM public.ac_installations i LEFT JOIN pg_database d
              ON d.datname = 'acdb_' || replace(i.install_key::text, '-', '')
            WHERE d.oid IS NULL OR NOT d.datallowconn
        ) THEN
            RAISE EXCEPTION 'Registered module database is missing or closed. Check recovery before backup.';
        END IF;
    END IF;
END $check$;
CHECK_BACKUP
runuser -u postgres -- pg_dumpall --quote-all-identifiers > "$work/cluster.sql"
tar czf "$work/shared.tar.gz" -C /srv/admincore shared
readlink /srv/admincore/current > "$work/release.txt"
tar czf "$dest.partial" -C "$work" cluster.sql shared.tar.gz release.txt
mv -T "$dest.partial" "$dest"

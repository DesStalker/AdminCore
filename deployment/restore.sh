#!/usr/bin/env bash
# Restore one trusted AdminCore backup into a NEW Ubuntu PostgreSQL cluster.
# Usage: sudo bash restore.sh backup.tar.gz 18 ac_restore 55434 /srv/rehearsal
set -euo pipefail
umask 077
if [[ $# != 5 || $(id -u) != 0 ]]; then
    echo 'Usage (root): restore.sh <archive> <pg-major> <new-cluster> <port> <new-output-directory>' >&2
    exit 2
fi
archive=$(realpath -e "$1")
version=$2
name=$3
port=$4
output=$(realpath -m "$5")
[[ -f "$archive" && "$version" =~ ^[0-9]+$ && "$version" -ge 16 ]]
[[ "$name" =~ ^[a-z][a-z0-9_]{0,40}$ && "$port" =~ ^[1-9][0-9]{0,4}$ && "$port" -le 65535 ]]
if [[ -e "/etc/postgresql/$version/$name" || -e "/var/lib/postgresql/$version/$name" || -e "$output" ]]; then
    echo 'Restore requires a new cluster name and a new output directory.' >&2
    exit 1
fi
if pg_lsclusters --no-header | awk -v p="$port" '$3==p {found=1} END {exit !found}'; then
    echo 'A PostgreSQL cluster already uses that port.' >&2
    exit 1
fi
if ss -H -ltn "sport = :$port" | grep -q .; then
    echo 'TCP port already in use.' >&2
    exit 1
fi
mkdir -m 0700 "$output"
log="$output/restore.log"
bootstrap="ac_restore_$(tr -d '-' < /proc/sys/kernel/random/uuid)"
loader="ac_loader_$(tr -d '-' < /proc/sys/kernel/random/uuid)"
pg_createcluster --start-conf=manual -p "$port" "$version" "$name" -- \
    "--username=$bootstrap" --auth-local=peer --auth-host=scram-sha-256 >> "$log" 2>&1
conf="/etc/postgresql/$version/$name"
# Only the postgres OS account can use either temporary identity.
sed -i "1i local all $bootstrap,$loader peer map=ac_restore_bootstrap" "$conf/pg_hba.conf"
printf '\nac_restore_bootstrap postgres %s\nac_restore_bootstrap postgres %s\n' "$bootstrap" "$loader" >> "$conf/pg_ident.conf"
started=false
on_failure() {
    if [[ $started == true ]]; then pg_ctlcluster "$version" "$name" stop >> "$log" 2>&1 || true; fi
    echo "Restore interrupted. Inspect the root-only log in $output and retry into a fresh target." >&2
}
trap on_failure ERR
pg_ctlcluster "$version" "$name" start >> "$log" 2>&1
started=true
# Explicit socket and port keep restore independent of libpq defaults.
psql_bin="/usr/lib/postgresql/$version/bin/psql"
client=(runuser -u postgres -- "$psql_bin" -X -q -h /var/run/postgresql -p "$port" -v ON_ERROR_STOP=1)
"${client[@]}" -U "$bootstrap" -d postgres -c "CREATE ROLE $loader LOGIN SUPERUSER" >> "$log" 2>&1
# pg_dumpall emits GRANTED BY postgres for PG16+ role memberships. That
# grantor must regain the built-in bootstrap identity (OID 10). Rename the
# fresh bootstrap at the original role declaration under a separate session.
tar -xOzf "$archive" cluster.sql | awk -v b="$bootstrap" '
    !mapped && $0 == "CREATE ROLE \"postgres\";" { print "ALTER ROLE " b " RENAME TO postgres;"; mapped=1; next }
    { print }
    END { if (!mapped) exit 1 }
' | "${client[@]}" -U "$loader" -d postgres >> "$log" 2>&1
tar -xOzf "$archive" shared.tar.gz | tar --no-same-owner -xz -C "$output" shared
tar -xOzf "$archive" release.txt > "$output/release.txt"
getent passwd admincore >/dev/null || useradd --system --home /srv/admincore --shell /usr/sbin/nologin admincore
chown -R admincore:admincore "$output/shared"
chmod 0700 "$output/shared"
sed -i "/^local all $bootstrap,$loader peer map=ac_restore_bootstrap$/d" "$conf/pg_hba.conf"
sed -i "/^ac_restore_bootstrap postgres $bootstrap$/d; /^ac_restore_bootstrap postgres $loader$/d" "$conf/pg_ident.conf"
sed -i '1i local postgres admincore_provisioner peer map=admincore_provisioning' "$conf/pg_hba.conf"
printf '\nadmincore_provisioning admincore admincore_provisioner\n' >> "$conf/pg_ident.conf"
"${client[@]}" -U postgres -d postgres -c "DROP ROLE $loader" >> "$log" 2>&1
pg_ctlcluster "$version" "$name" reload >> "$log" 2>&1
# pg_dumpall normally connects to pre-existing postgres/template1, so their
# source database ACLs may be missing even when all application data restored.
"${client[@]}" -U postgres -d postgres < "$(dirname "$0")/db/setup.sql" >> "$log" 2>&1
"${client[@]}" -U postgres -d postgres >> "$log" 2>&1 <<'SQL'
DO $check$
BEGIN
    IF EXISTS (
        SELECT FROM pg_roles AS r CROSS JOIN pg_database AS d
        WHERE r.rolname ~ '^acrole_[0-9a-f]{32}$' AND d.datallowconn
          AND (r.rolsuper OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolbypassrls
               OR has_database_privilege(r.oid, d.oid, 'CONNECT') <> (d.datname = 'acdb_' || substr(r.rolname, 8)))
    ) THEN
        RAISE EXCEPTION 'Unexpected restored module-role privileges';
    END IF;
END $check$;
SQL
runuser -u admincore -- "$psql_bin" -XAtq -h /var/run/postgresql -p "$port" -d admincore \
    -c 'SELECT count(*) FROM ac_installations WHERE NOT preparing' > "$output/installed-count.txt"
runuser -u admincore -- "$psql_bin" -XAtq -h /var/run/postgresql -p "$port" -U admincore_provisioner \
    -d postgres -c 'SELECT current_user' >> "$log" 2>&1
chgrp admincore "$output"
chmod 0710 "$output"
trap - ERR
echo "Restored cluster $version/$name on port $port. Module state is under $output/shared."

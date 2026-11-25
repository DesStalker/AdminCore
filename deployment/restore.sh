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
pg_createcluster --start-conf=manual -p "$port" "$version" "$name" -- \
    "--username=$bootstrap" --auth-local=peer --auth-host=scram-sha-256 >> "$log" 2>&1
conf="/etc/postgresql/$version/$name"
# Peer authentication allows only the postgres OS account to act as the new
# bootstrap superuser. The incoming pg_dumpall will create its own postgres role.
sed -i "1i local all $bootstrap peer map=ac_restore_bootstrap" "$conf/pg_hba.conf"
printf '\nac_restore_bootstrap postgres %s\n' "$bootstrap" >> "$conf/pg_ident.conf"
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
tar -xOzf "$archive" cluster.sql | "${client[@]}" -U "$bootstrap" -d postgres >> "$log" 2>&1
tar -xOzf "$archive" shared.tar.gz | tar --no-same-owner -xz -C "$output" shared
tar -xOzf "$archive" release.txt > "$output/release.txt"
getent passwd admincore >/dev/null || useradd --system --home /srv/admincore --shell /usr/sbin/nologin admincore
chown -R admincore:admincore "$output/shared"
chmod 0700 "$output/shared"
sed -i "/^local all $bootstrap peer map=ac_restore_bootstrap$/d" "$conf/pg_hba.conf"
sed -i "/^ac_restore_bootstrap postgres $bootstrap$/d" "$conf/pg_ident.conf"
sed -i '1i local postgres admincore_provisioner peer map=admincore_provisioning' "$conf/pg_hba.conf"
printf '\nadmincore_provisioning admincore admincore_provisioner\n' >> "$conf/pg_ident.conf"
"${client[@]}" -U postgres -d postgres -c "ALTER ROLE $bootstrap NOLOGIN" >> "$log" 2>&1
pg_ctlcluster "$version" "$name" reload >> "$log" 2>&1
runuser -u admincore -- "$psql_bin" -XAtq -h /var/run/postgresql -p "$port" -d admincore \
    -c 'SELECT count(*) FROM ac_installations WHERE NOT preparing' > "$output/installed-count.txt"
runuser -u admincore -- "$psql_bin" -XAtq -h /var/run/postgresql -p "$port" -U admincore_provisioner \
    -d postgres -c 'SELECT current_user' >> "$log" 2>&1
trap - ERR
echo "Restored cluster $version/$name on port $port. Module state is under $output/shared."

#!/usr/bin/env bash
# Run from the kit's configured docker/ directory after importing the four modules.
# Emits only role counts, table counts and digests, suitable for restore comparison.
set -euo pipefail
docker compose exec -T db gosu postgres bash -se <<'CHECK'
set -euo pipefail
export PGOPTIONS="-c default_transaction_read_only=on -c timezone=UTC"
psqlx=(psql -XAtq -v ON_ERROR_STOP=1)
core() { "${psqlx[@]}" -d admincore -c "$1"; }
tables() {
    "${psqlx[@]}" -d "$1" -c "SELECT '$2',count(*),encode(sha256(convert_to(coalesce(string_agg(s,E'\n' ORDER BY s COLLATE \"C\"),''),'utf8')),'hex') FROM (SELECT to_jsonb(r)::text s FROM $2 r) q"
}
[[ $(core "SELECT count(*) FROM ac_installations WHERE NOT preparing AND enabled") == 4 ]]
[[ $(core "SELECT count(*) FROM pg_roles WHERE rolname IN ('admincore','admincore_provisioner') AND NOT rolsuper AND NOT rolbypassrls") == 2 ]]
[[ $(core "SELECT count(*) FROM pg_roles WHERE rolname='admincore' AND NOT rolcreaterole AND NOT rolcreatedb") == 1 ]]
tables admincore core_accounts
tables admincore core_access_groups
tables admincore core_group_members
tables admincore core_initial_decisions
core "SELECT module_id,install_key,enabled FROM ac_installations ORDER BY module_id"
mapfile -t databases < <(core "SELECT datname FROM pg_database WHERE datallowconn ORDER BY datname")
connections=0; denied=0
while IFS='|' read -r module key password; do
    [[ $key =~ ^[0-9a-f]{32}$ && $password =~ ^[0-9a-fA-F]+$ ]]
    role="acrole_$key"; own="acdb_$key"
    [[ $(core "SELECT count(*) FROM pg_roles WHERE rolname='$role' AND NOT (rolsuper OR rolcreaterole OR rolcreatedb OR rolreplication OR rolbypassrls)") == 1 ]]
    case "$module" in
        notes) tables "$own" notes ;;
        tasks) tables "$own" tickets; tables "$own" ticket_history ;;
        printers) tables "$own" printers; tables "$own" state_history ;;
        notifications) tables "$own" inbox_messages ;;
        *) exit 1 ;;
    esac
    for target in "${databases[@]}"; do
        if PGPASSWORD=$password "${psqlx[@]}" -h 127.0.0.1 -U "$role" -d "$target" -c 'SELECT 1' >/dev/null 2>&1; then
            [[ $target == "$own" ]]; ((connections+=1))
        else
            [[ $target != "$own" ]]; ((denied+=1))
        fi
    done
done < <(core "SELECT module_id,replace(install_key::text,'-',''),db_password FROM ac_installations ORDER BY module_id")
[[ $connections == 4 && $denied == 24 ]]
echo "SCRAM module connections allowed=$connections denied=$denied; core and provisioner are distinct non-superuser roles."
CHECK

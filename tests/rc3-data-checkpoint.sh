#!/usr/bin/env bash
# Read-only migration checkpoint. Only table names, counts and a digest leave PostgreSQL.
set -euo pipefail
port=${1:-5432}
[[ "$port" =~ ^[0-9]+$ ]]
export PGOPTIONS="-c default_transaction_read_only=on -c timezone=UTC"
psql_read() { psql -XAtq -v ON_ERROR_STOP=1 -h /var/run/postgresql -p "$port" -d "$1" -c "$2"; }
checkpoint() {
    local db=$1 table=$2 expression=$3
    psql_read "$db" "SELECT '$table', count(*), encode(sha256(convert_to(COALESCE(string_agg(v,E'\n' ORDER BY v COLLATE \"C\"),''),'UTF8')),'hex') FROM (SELECT ($expression)::text v FROM $table AS r) rows"
}
# RC.3 introduced this preference. Older upgrade comparisons can omit it explicitly.
if [[ ${2:-} == --before-rc3 ]]; then
    checkpoint admincore core_accounts "to_jsonb(r) - 'feature_visibility'"
else
    checkpoint admincore core_accounts 'to_jsonb(r)'
fi
checkpoint admincore core_group_members 'to_jsonb(r)'
checkpoint admincore core_access_groups 'to_jsonb(r)'
if [[ ${2:-} == --release-state ]]; then
    checkpoint admincore core_settings 'to_jsonb(r)'
    checkpoint admincore ac_installations 'to_jsonb(r)'
fi
while IFS='|' read -r module db; do
    [[ "$db" =~ ^acdb_[0-9a-f]{32}$ ]]
    case "$module" in
        notes) checkpoint "$db" notes 'to_jsonb(r)';;
        tasks) checkpoint "$db" tickets 'to_jsonb(r)'; checkpoint "$db" ticket_history 'to_jsonb(r)';;
        printers) checkpoint "$db" printers 'to_jsonb(r)'; checkpoint "$db" state_history 'to_jsonb(r)';;
    esac
done < <(psql_read admincore "SELECT module_id, 'acdb_' || replace(install_key::text,'-','') FROM ac_installations ORDER BY module_id")

#!/usr/bin/env bash
# Run as root on the dedicated deployed host. Test the actual module credentials.
set -euo pipefail
IFS=$'\t' read -r suffix PGPASSWORD < <(runuser -u admincore -- psql -XAt -F $'\t' -d admincore -c \
  "SELECT replace(install_key::text,'-',''), db_password FROM ac_installations WHERE module_id='notes' AND NOT preparing")
[[ $suffix =~ ^[[:xdigit:]]{32}$ ]]
export PGPASSWORD PGUSER="acrole_$suffix" PGHOST=127.0.0.1
psql -XAt -d "acdb_$suffix" -c 'SELECT current_database(),current_user,count(*) FROM notes'
attrs=$(psql -XAt -d "acdb_$suffix" -c 'SELECT rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls FROM pg_roles WHERE rolname=current_user')
[[ "$attrs" == f ]]
for foreign_db in postgres admincore template1; do
    if output=$(LC_ALL=C psql -XAt -d "$foreign_db" -c 'SELECT 1' 2>&1); then
        echo "Unexpected access to $foreign_db" >&2; exit 1
    fi
    [[ "$output" == *'permission denied for database'* ]]
    echo "Access denied: $foreign_db"
done

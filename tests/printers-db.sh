#!/usr/bin/env bash
# Run under the PostgreSQL OS administrator on an installation with printers and tasks.
set -euo pipefail
port=${PGPORT:-5432}
module_row() {
    psql -X -p "$port" -d admincore -At -F $'\t' -v ON_ERROR_STOP=1 -c \
        "SELECT replace(install_key::text,'-',''), db_password FROM ac_installations WHERE module_id='$1' AND NOT preparing"
}
IFS=$'\t' read -r key printer_password < <(module_row printers)
tasks_key=$(psql -X -p "$port" -d admincore -At -v ON_ERROR_STOP=1 -c \
    "SELECT replace(install_key::text,'-','') FROM ac_installations WHERE module_id='tasks' AND NOT preparing")
[[ "$key" =~ ^[0-9a-f]{32}$ && "$tasks_key" =~ ^[0-9a-f]{32}$ && "$key" != "$tasks_key" && -n "$printer_password" ]]
export PGHOST=127.0.0.1 PGPORT="$port" PGUSER="acrole_$key" PGPASSWORD="$printer_password" LC_ALL=C
psql -XAt -d "acdb_$key" -v ON_ERROR_STOP=1 -c \
    "SELECT current_database(),current_user,count(*) FROM printers"
for other in admincore postgres template1 "acdb_$tasks_key"; do
    if denial=$(psql -XAt -d "$other" -c 'SELECT 1' 2>&1); then
        echo "Unexpected printer role access to $other" >&2
        exit 1
    fi
    [[ "$denial" == *"permission denied for database"* ]]
    echo "PASS printer role denied direct CONNECT to $other"
done

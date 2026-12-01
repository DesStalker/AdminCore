#!/usr/bin/env bash
# Invoked by the official PostgreSQL entrypoint before it starts accepting TCP.
set -euo pipefail
psql -X -q -v ON_ERROR_STOP=1 -U postgres -d postgres -f /opt/admincore/setup.sql
export CORE_SECRET=$(< /run/secrets/core_password)
export PROVISIONER_SECRET=$(< /run/secrets/provisioner_password)
psql -X -q -v ON_ERROR_STOP=1 -U postgres -d postgres <<'SQL'
\getenv core CORE_SECRET
\getenv provisioner PROVISIONER_SECRET
SET log_statement = 'none';
ALTER ROLE admincore PASSWORD :'core';
ALTER ROLE admincore_provisioner PASSWORD :'provisioner';
SQL
# Only the DB container's postgres OS user can use the cluster superuser.
cat > "$PGDATA/pg_hba.conf" <<'HBA'
local all postgres peer
local all all reject
host all postgres all reject
host admincore admincore all scram-sha-256
host postgres admincore_provisioner all scram-sha-256
host all /^acrole_[0-9a-f]{32}$ all scram-sha-256
host all all all reject
HBA
touch "$PGDATA/.admincore-ready"

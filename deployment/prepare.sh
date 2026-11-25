#!/usr/bin/env bash
# Ubuntu, dedicated PostgreSQL 16+ cluster, run as root. Paths are discovered from PostgreSQL.
set -euo pipefail
cd "$(dirname "$0")"
id admincore >/dev/null 2>&1 || useradd --system --home /srv/admincore --shell /usr/sbin/nologin admincore
install -d -m 0750 -o root -g admincore /srv/admincore /srv/admincore/releases /etc/admincore
install -d -m 0700 -o admincore -g admincore /srv/admincore/shared
runuser -u postgres -- psql -X -d postgres -v ON_ERROR_STOP=1 < db/setup.sql
hba=$(runuser -u postgres -- psql -XAtc 'SHOW hba_file')
ident=$(runuser -u postgres -- psql -XAtc 'SHOW ident_file')
rule='local postgres admincore_provisioner peer map=admincore_provisioning'
if ! grep -Fxq "$rule" "$hba"; then
    cp -p --backup=numbered "$hba" "$hba.before-admincore"
    sed -i "1i $rule" "$hba"
fi
mapping='admincore_provisioning admincore admincore_provisioner'
if ! grep -Fxq "$mapping" "$ident"; then
    cp -p --backup=numbered "$ident" "$ident.before-admincore"
    printf '\n%s\n' "$mapping" >> "$ident"
fi
runuser -u postgres -- psql -XAtc 'SELECT pg_reload_conf()'
runuser -u admincore -- psql -XAt -U admincore_provisioner -d postgres -c 'SELECT current_user'
runuser -u admincore -- psql -XAt -d admincore -c 'SELECT current_user'
install -m 0640 -o root -g admincore server.env /etc/admincore/server.env
install -m 0644 admincore.service /etc/systemd/system/admincore.service
systemctl daemon-reload

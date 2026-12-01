#!/usr/bin/env bash
set -euo pipefail
core=$(< /run/secrets/core_password)
provisioner=$(< /run/secrets/provisioner_password)
[[ $core =~ ^[a-f0-9]{64}$ && $provisioner =~ ^[a-f0-9]{64}$ ]] || { echo 'Invalid database secret format' >&2; exit 1; }
export AdminCore__CoreConnection="Host=db;Database=admincore;Username=admincore;Password=$core;SSL Mode=Disable"
export AdminCore__ProvisionerConnection="Host=db;Database=postgres;Username=admincore_provisioner;Password=$provisioner;SSL Mode=Disable"
exec dotnet /opt/admincore/server/AdminCore.Server.dll "$@"

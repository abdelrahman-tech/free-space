#!/usr/bin/env bash
# Starts the sandbox PostgreSQL 18.6 cluster used for integration tests (port 54318, SCRAM auth).
# Developers with their own PostgreSQL 18.x can ignore this and set FREESPACE_TEST_DB instead.
set -euo pipefail
if ! su postgres -c "/opt/pg18/bin/pg_ctl -D /var/lib/pg18/data status" >/dev/null 2>&1; then
  su postgres -c "/opt/pg18/bin/pg_ctl -D /var/lib/pg18/data -o '-p 54318 -c listen_addresses=127.0.0.1 -c unix_socket_directories=/tmp' -l /var/lib/pg18/server.log -w start"
fi

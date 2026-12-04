#!/usr/bin/env bash
# Runs the Dagforge control plane and one worker inside a single Render web
# service. Render exposes only $PORT publicly; the worker reaches the gRPC
# endpoint over loopback.
set -euo pipefail

# Start each process from its publish directory: ASP.NET uses the current
# directory as the content root, so appsettings.json (and wwwroot for the API)
# must be resolvable. Running from /app would silently drop the gRPC endpoint
# configuration and the dashboard.
( cd /app/api && exec dotnet Dagforge.Api.dll ) &
api_pid=$!

# Kestrel binds the gRPC endpoint only after startup migrations finish, so a
# successful TCP connect also means the schema is ready for the worker.
ready=0
for _ in $(seq 1 90); do
  if ! kill -0 "$api_pid" 2>/dev/null; then
    echo "API process exited before the gRPC endpoint became ready." >&2
    exit 1
  fi
  if (echo > /dev/tcp/127.0.0.1/5051) 2>/dev/null; then
    ready=1
    break
  fi
  sleep 1
done

if [ "$ready" -ne 1 ]; then
  echo "gRPC endpoint 127.0.0.1:5051 did not become ready within 90s." >&2
  kill -TERM "$api_pid" 2>/dev/null || true
  exit 1
fi

( cd /app/worker && exec dotnet Dagforge.Worker.dll ) &
worker_pid=$!

shutdown() {
  kill -TERM "$api_pid" "$worker_pid" 2>/dev/null || true
}
trap shutdown TERM INT

# If either process exits, stop the other and let Render restart the service.
set +e
wait -n "$api_pid" "$worker_pid"
status=$?
shutdown
wait || true
exit "$status"

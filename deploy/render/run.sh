#!/usr/bin/env bash
# Runs the Dagforge control plane and one worker inside a single Render web
# service. Render exposes only $PORT publicly; the worker reaches the gRPC
# endpoint over loopback.
set -euo pipefail

dotnet /app/api/Dagforge.Api.dll &
api_pid=$!

# Kestrel binds the gRPC endpoint only after startup migrations finish, so a
# successful TCP connect also means the schema is ready for the worker.
for _ in $(seq 1 90); do
  if ! kill -0 "$api_pid" 2>/dev/null; then
    break
  fi
  if (echo > /dev/tcp/127.0.0.1/5051) 2>/dev/null; then
    break
  fi
  sleep 1
done

dotnet /app/worker/Dagforge.Worker.dll &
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

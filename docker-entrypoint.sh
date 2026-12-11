#!/bin/sh
# Runs both processes of the image. The container exits as soon as either one
# dies, and SIGTERM / SIGINT reach both, so the backend's stop hooks flush stats.
set -u

(cd /app/backend && ASPNETCORE_URLS=http://127.0.0.1:1011 exec dotnet Presence.dll) &
backend=$!
(cd /app/frontend && BACKEND_URL=http://127.0.0.1:1011 HOSTNAME=0.0.0.0 PORT=1010 exec node --import ./socket-address.ts server.js) &
frontend=$!

stop_all() {
  for pid in "$backend" "$frontend"; do
    if kill -0 "$pid" 2>/dev/null; then
      kill -TERM "$pid"
    fi
  done
}

stopping=0
trap 'stopping=1; stop_all' TERM INT

# Polls instead of `wait -n`: busybox's misses a child that died before the call.
# Waiting on the sleep lets the shell reap dead children and run the trap at once.
while kill -0 "$backend" 2>/dev/null && kill -0 "$frontend" 2>/dev/null; do
  sleep 1 &
  wait $!
done

if kill -0 "$backend" 2>/dev/null; then
  first=$frontend
else
  first=$backend
fi
wait "$first"
status=$?
stop_all
wait

if [ "$stopping" -eq 1 ]; then
  exit 0
fi
exit "$status"

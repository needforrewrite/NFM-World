#!/bin/sh
# Docker mounts /sys/fs/cgroup read-only; the game master creates one cgroup per race.
mount -o remount,rw /sys/fs/cgroup 2>/dev/null || echo "warning: could not remount /sys/fs/cgroup read-write" >&2
exec dotnet NFMWorld.Server.Game.dll "$@"

# Game Master image.
#
# WebRTC (browser racers) is compiled in as managed code only: libdatachannel 0.25.0 is a
# native dependency that the managed Maxine.DataChannel package deliberately does not
# bundle. The native-build stage below builds it from the pinned upstream tag so the
# published image is runnable on Linux with GM_WEBRTC_ENABLED=true; the local Windows
# path uses the official datachannel.dll placed beside the executable (or pointed to by
# GM_WEBRTC_NATIVE_PATH). With WebRTC disabled (the default) the library is never loaded.
#
# Enabling browser racers in production ALSO requires, at deploy time:
#   GM_WEBRTC_ENABLED=true
#   GM_WEBRTC_ICE_SERVERS=stun:... / turn:user:pass@host (recommended; TURN credentials stay in env, never in code or logs)
# Offers reach this container only relayed by the lobby over its signed HTTP API
# (POST /webrtc/offer); there is no public browser signaling URL to publish.
# Publish GM_WEBRTC_PORT (default 7004) over UDP and allow it through the firewall.
# STUN discovers its public address behind Docker NAT.
FROM debian:trixie-slim AS native-build
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates cmake g++ git libssl-dev libsrtp2-dev ninja-build \
    && rm -rf /var/lib/apt/lists/*
RUN git clone --depth 1 --recurse-submodules --branch v0.25.0 https://github.com/paullouisageneau/libdatachannel.git /src/libdatachannel \
    && cmake -S /src/libdatachannel -B /src/libdatachannel/build -GNinja \
        -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON -DNO_EXAMPLES=ON -DNO_TESTS=ON \
        -DCMAKE_INSTALL_PREFIX=/opt/libdatachannel \
    && cmake --build /src/libdatachannel/build \
    && cmake --install /src/libdatachannel/build \
    && test -f /opt/libdatachannel/lib/libdatachannel.so

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
# The build needs every submodule (CasCore, MemoryPack, FixedMathSharp, ...). `docker build`
# copies files, not git metadata, so clone/submodule first: git clone --recurse-submodules.
COPY . .
# Stable releases put the anti-cheat server module in server-guard/ and pass NFMW_OFFICIAL=true.
ARG NFMW_OFFICIAL=false
RUN dotnet publish NFMWorld.Server.Game/NFMWorld.Server.Game.csproj -c Release -o /app -p:NfmwOfficial=$NFMW_OFFICIAL
RUN if [ "$NFMW_OFFICIAL" = true ]; then cp server-guard/libnfmw_server_guard.so /app/; fi

FROM mcr.microsoft.com/dotnet/runtime:11.0
# Debian 13 (trixie), matching the native-build stage above: the OpenSSL runtime package
# is libssl3t64 there (libssl3 is the pre-trixie name); the libsrtp2 runtime is libsrtp2-1.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libssl3t64 libsrtp2-1 \
    && rm -rf /var/lib/apt/lists/*
COPY --from=native-build /opt/libdatachannel/lib/libdatachannel.so* /usr/local/lib/
COPY --from=native-build /src/libdatachannel/LICENSE /usr/share/doc/libdatachannel/LICENSE
RUN ldconfig \
    && ldd /usr/local/lib/libdatachannel.so > /tmp/libdatachannel-deps \
    && ! grep -q "not found" /tmp/libdatachannel-deps \
    && rm /tmp/libdatachannel-deps
WORKDIR /app
# The gamemode and AI plugins publish into data/gamemodes and data/ais beside the exe; the
# game master loads them by path, so the whole tree has to come across.
COPY --from=build /app .
ENV GM_GAME_PORT=7002
ENV GM_HTTP_ENDPOINT="http://+:7003/"
# WebRTC ships installed but disabled: flipping GM_WEBRTC_ENABLED=true (plus
# GM_WEBRTC_ICE_SERVERS) at deploy time needs no rebuild, and a GM with WebRTC
# disabled never loads the native library.
ENV GM_WEBRTC_ENABLED=false
ENV GM_WEBRTC_NATIVE_PATH=/usr/local/lib/libdatachannel.so
EXPOSE 7002/udp
EXPOSE 7004/udp
EXPOSE 7003
# Remounts the cgroup tree writable so the game master can limit each race's worker.
COPY --from=build /src/NFMWorld.Server.Game/docker-entrypoint.sh /app/docker-entrypoint.sh
RUN chmod +x /app/docker-entrypoint.sh
ENTRYPOINT ["/app/docker-entrypoint.sh"]

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
# Stable releases put the anti-cheat server module in server-guard/ and pass NFMW_OFFICIAL=true.
ARG NFMW_OFFICIAL=false
RUN dotnet publish NFMWorld.Archive/NFMWorld.Archive.csproj -c Release -o /app -p:NfmwOfficial=$NFMW_OFFICIAL
RUN if [ "$NFMW_OFFICIAL" = true ]; then cp server-guard/libnfmw_server_guard.so /app/; fi
# Uploads and time trials are validated out of process; publish it beside the app.
RUN dotnet publish NFMWorld.Archive.Validator/NFMWorld.Archive.Validator.csproj -c Release -o /validator
RUN if [ "$NFMW_OFFICIAL" = true ]; then cp server-guard/libnfmw_server_guard.so /validator/; fi

FROM debian:trixie-slim AS thumbnail-browser
RUN apt-get update && apt-get install -y --no-install-recommends chromium ca-certificates && rm -rf /var/lib/apt/lists/*
ENV HOME=/tmp
USER 65534:65534
ENTRYPOINT ["/usr/bin/chromium", "--headless=new", "--no-sandbox", "--remote-debugging-port=9222", "--remote-debugging-address=127.0.0.1", "--user-data-dir=/tmp/nfmw-preview", "--disable-background-networking", "--disable-dev-shm-usage", "--use-angle=swiftshader", "--enable-unsafe-swiftshader", "about:blank"]

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
RUN apt-get update && apt-get install -y --no-install-recommends ffmpeg && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
COPY --from=build /validator /validator
# Database and uploads live here; mount a volume at /data.
ENV Archive__Database="Data Source=/data/archive.db"
ENV Archive__StorageRoot="/data/storage"
ENV Archive__ValidatorPath="/validator/NFMWorld.Archive.Validator"
ENV Archive__ValidatorWorkingDirectory="/validator"
# Where the asset-preview build is deployed (the browser build's /preview/); the asset pages frame it.
ENV Archive__GamePreviewUrl="https://play.nfmw.net/preview"
VOLUME /data
EXPOSE 8080
ENTRYPOINT ["dotnet", "NFMWorld.Archive.dll"]

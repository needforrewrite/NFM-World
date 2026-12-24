FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
# The build needs every submodule (CasCore, MemoryPack, FixedMathSharp, ...). `docker build`
# copies files, not git metadata, so clone/submodule first: git clone --recurse-submodules.
COPY . .
# Stable releases put the anti-cheat server module in server-guard/ and pass NFMW_OFFICIAL=true.
ARG NFMW_OFFICIAL=false
RUN dotnet publish NFMWorld.Server.Lobby/NFMWorld.Server.Lobby.csproj -c Release -o /app -p:NfmwOfficial=$NFMW_OFFICIAL
RUN if [ "$NFMW_OFFICIAL" = true ]; then cp server-guard/libnfmw_server_guard.so /app/; fi

FROM mcr.microsoft.com/dotnet/runtime:11.0
WORKDIR /app
COPY --from=build /app .
ENV LOBBY_HTTP_ENDPOINT="http://+:7001/"
EXPOSE 7001
ENTRYPOINT ["dotnet", "NFMWorld.Server.Lobby.dll"]

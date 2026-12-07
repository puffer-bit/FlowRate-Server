# The control panel frontend; only its built files reach the final image
FROM node:24-bookworm-slim AS panel
WORKDIR /src/Web/admin-panel
COPY Web/admin-panel/package.json Web/admin-panel/package-lock.json ./
RUN --mount=type=cache,target=/root/.npm npm ci
COPY Web/admin-panel/ ./
# Writes to /src/Server/Server.Asp/Web/wwwroot/panel, see vite.config.ts
RUN npm run build

# The browser client the coordinators serve at /app, a release of FlowRate-Client named in web-client.json and checked
# by its SHA-256. An empty version builds the image without it. WEB_CLIENT_VERSION and WEB_CLIENT_SHA256 take the
# place of the file, to try another release
FROM alpine:3.22 AS web
ARG WEB_CLIENT_VERSION=
ARG WEB_CLIENT_SHA256=
COPY Server/Server.Asp/web-client.json /tmp/web-client.json
RUN set -eu; \
    version=${WEB_CLIENT_VERSION:-$(sed -n 's/.*"version" *: *"\([^"]*\)".*/\1/p' /tmp/web-client.json)}; \
    sha256=${WEB_CLIENT_SHA256:-$(sed -n 's/.*"sha256" *: *"\([^"]*\)".*/\1/p' /tmp/web-client.json)}; \
    mkdir -p /web; \
    if [ -z "$version" ]; then echo "No web client: web-client.json names no version"; exit 0; fi; \
    [ -n "$sha256" ] || { echo "error: web-client.json names version $version without its sha256" >&2; exit 1; }; \
    wget -q -O /tmp/web.zip \
        "https://github.com/puffer-bit/FlowRate-Client/releases/download/v$version/FlowRateClient-$version-web.zip"; \
    echo "$sha256  /tmp/web.zip" | sha256sum -c -; \
    unzip -q /tmp/web.zip -d /web; \
    rm /tmp/web.zip; \
    [ -f /web/index.html ] || { echo "error: the web client $version has no index.html" >&2; exit 1; }

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN --mount=type=cache,target=/root/.nuget/packages \
    dotnet publish Server/Server.Asp/Server.Asp.csproj -c Release -o /out -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# Links the image on ghcr.io to the repository
LABEL org.opencontainers.image.source=https://github.com/puffer-bit/FlowRate-Server
WORKDIR /app
COPY --from=build /out .
COPY --from=panel /src/Server/Server.Asp/Web/wwwroot/panel Web/wwwroot/panel
COPY --from=web /web Web/wwwroot/app
RUN mkdir -p /data /logs && chown app:app /data /logs
# Port 80 answers the checks of Let's Encrypt; the app user may bind it without root
RUN apt-get update \
    && apt-get install -y --no-install-recommends libcap2-bin \
    && setcap cap_net_bind_service=+ep "$(readlink -f /usr/share/dotnet/dotnet)" \
    && apt-get purge -y libcap2-bin && apt-get autoremove -y && rm -rf /var/lib/apt/lists/*
ENV ASPNETCORE_ENVIRONMENT=Production \
    Storage__Directory=/data \
    Serilog__WriteTo__0__Args__configure__1__Args__path=/logs/log-.txt \
    Orchestrator__LocalSfuHost=mediasoup
USER app
EXPOSE 80 7114 26666
ENTRYPOINT ["dotnet", "Server.Asp.dll"]

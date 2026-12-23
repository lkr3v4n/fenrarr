FROM --platform=linux/amd64 mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Restored on its own, so that packages are only downloaded again when a project file changes.
COPY global.json Directory.Build.props ./
COPY src/Fenrarr.Core/Fenrarr.Core.csproj src/Fenrarr.Core/
COPY src/Fenrarr.Infrastructure/Fenrarr.Infrastructure.csproj src/Fenrarr.Infrastructure/
COPY src/Fenrarr.Web/Fenrarr.Web.csproj src/Fenrarr.Web/
RUN dotnet restore src/Fenrarr.Web --runtime linux-x64

COPY LICENSE ./
COPY src src
ARG VERSION=1.0.0
RUN dotnet publish src/Fenrarr.Web --no-restore --configuration Release --runtime linux-x64 --no-self-contained \
        -p:Version=$VERSION -p:UseAppHost=false --output /image/app \
    && cp LICENSE /image/app/ \
    && mkdir /image/config /image/data

# No shell and no package manager: there is little here for a hostile archive to use.
FROM --platform=linux/amd64 mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra
ARG VERSION=1.0.0
LABEL org.opencontainers.image.title="Fenrarr" \
      org.opencontainers.image.description="Watches folders and safely extracts the zip and rar archives that land in them" \
      org.opencontainers.image.version=$VERSION \
      org.opencontainers.image.source="https://github.com/lkr3v4n/fenrarr" \
      org.opencontainers.image.licenses="MIT"

COPY --from=build /image/app /app
COPY --from=build --chown=99:100 /image/config /config
COPY --from=build --chown=99:100 /image/data /data

# Diagnostics would open a debugging socket in /tmp.
ENV UMASK=002 \
    DOTNET_EnableDiagnostics=0

WORKDIR /app
USER 99:100
EXPOSE 8080
VOLUME ["/config", "/data"]
HEALTHCHECK --interval=60s --timeout=10s --start-period=60s --start-interval=3s CMD ["dotnet", "/app/Fenrarr.Web.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "/app/Fenrarr.Web.dll"]

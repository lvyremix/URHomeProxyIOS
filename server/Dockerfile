FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy shared cross-platform files and server project
COPY windows/URHomeProxy/Core ./windows/URHomeProxy/Core
COPY windows/URHomeProxy/Data ./windows/URHomeProxy/Data
COPY windows/URHomeProxy/Models ./windows/URHomeProxy/Models
COPY windows/URHomeProxy/WebUI ./windows/URHomeProxy/WebUI
COPY server/URHomeProxy.Server ./server/URHomeProxy.Server

RUN dotnet publish server/URHomeProxy.Server/URHomeProxy.Server.csproj \
    -c Release \
    -o /app/publish \
    --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Create unprivileged user and persistent data volume
RUN mkdir -p /data && chown -R $APP_UID:$APP_UID /data /app
USER $APP_UID

COPY --from=build /app/publish .

ENV URHOME_PORT=18789 \
    URHOME_BIND=0.0.0.0 \
    URHOME_DATA_DIR=/data \
    URHOME_TRUST_PROXY=true

VOLUME ["/data"]
EXPOSE 18789

HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
    CMD bash -c 'exec 3<>/dev/tcp/127.0.0.1/${URHOME_PORT:-18789} && printf "GET /healthz HTTP/1.0\r\nHost: localhost\r\n\r\n" >&3 && grep -q "200 OK" <&3' || exit 1

ENTRYPOINT ["dotnet", "URHomeProxy.Server.dll"]

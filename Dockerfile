# Stage 1: Build frontend
FROM hub.1panel.dev/library/node:22-alpine AS frontend
WORKDIR /src
COPY frontend/ .
RUN npm config set registry https://registry.npmmirror.com
RUN npm ci && npx vite build --outDir /dist


# Stage 2: Build backend
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release

RUN apt-get update \
    && apt-get install -y --no-install-recommends clang zlib1g-dev \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /src
COPY ["backend/X.WebDAV.Server/X.WebDAV.Server.csproj", "backend/X.WebDAV.Server/"]
RUN dotnet restore "backend/X.WebDAV.Server/X.WebDAV.Server.csproj"

COPY . .
WORKDIR /src/backend/X.WebDAV.Server
RUN dotnet build "X.WebDAV.Server.csproj" -c $BUILD_CONFIGURATION -o /app/build


# Stage 3: Publish backend
FROM build AS publish
ARG BUILD_CONFIGURATION=Release

RUN dotnet publish "X.WebDAV.Server.csproj" \
    -c $BUILD_CONFIGURATION \
    -r linux-x64 \
    -p:PublishAot=true \
    -p:DebugType=none \
    -o /app/publish

RUN rm -f /app/publish/appsettings.Development.json


# Stage 4: Runtime
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0 AS final

LABEL maintainer="Lucifer <x-lucifer@qq.com>"
LABEL version="1.0.0"
LABEL description="高性能跨平台WebDAV文件管理"
LABEL website="https://github.com/X-Lucifer"
LABEL vendor="X/Lucifer"
LABEL license="MIT"
LABEL tags="webdav,dav,webdav-server,storage,http,carddav,caldav"
LABEL container.category="server"
LABEL tech.stack="asp.netcore,webdav,aot"

WORKDIR /app

COPY --from=publish /app/publish .

# 前端后台页面固定放在镜像内，不放 /data，避免被 volume 覆盖
COPY --from=frontend /dist /app/wwwroot/admin

ENV ASPNETCORE_URLS=http://+:8080
ENV STATIC_ROOT=/app/wwwroot
ENV DATA_DIR=/data
ENV LANG=C.UTF-8
ENV LC_ALL=C.UTF-8

EXPOSE 8080

VOLUME ["/data"]

ENTRYPOINT ["./X.WebDAV.Server"]
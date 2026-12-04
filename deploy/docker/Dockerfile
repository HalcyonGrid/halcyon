# syntax=docker/dockerfile:1.7

# The Halcyon container images (ADR 0028): one multi-stage Dockerfile, one target per image,
# built together by docker-bake.hcl. Context: the repository root.
#
#   docker buildx bake -f deploy/docker/docker-bake.hcl
#
# Targets: halcyon-simulator, halcyon-userserver, halcyon-gridserver, halcyon-messagingserver,
# halcyon-aperture, halcyon-inventoryserver, halcyon-offlinemessages, halcyon-gridpages, halcyon-imbridge, halcyon-tools. The simulator runs only as a grid region.

# The SDK matches mise.toml and global.json (11.0.100). The runtime is ASP.NET Core, the chiseled "extra" variant (ICU and
# time zone data, no shell, package manager or curl), shared by every image. Both are pinned by digest;
# docs/containers.md says how to update them.
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:11.0.100-resolute@sha256:65f3c7c6a25a239ab3e6719f2896147e7b68242ff2d8818dd70498bde6ef8bea
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra@sha256:cea9d5494f358fe43082300c24d1cd9f651066b6b7de1e5735bca8d3ade68649


# The build stage always runs on the machine doing the build (BUILDPLATFORM) and publishes for the image's platform
# (TARGETARCH, "amd64" or "arm64"): the output is framework-dependent managed code plus the native libraries of the
# target's runtime identifier, so no emulation (QEMU) is needed to build linux/arm64 on an amd64 machine, or the reverse.
# The runtime stages only copy files, so they need none either.
FROM --platform=$BUILDPLATFORM ${SDK_IMAGE} AS build
# The version of the build ("10.0.0", or "10.0.0-rc.1" for a release candidate); empty keeps the one in Directory.Build.props, a development build (10.0.0-dev).
ARG VERSION=
ARG TARGETARCH
WORKDIR /src
COPY . .
# Framework-dependent, Release, linux-x64 or linux-arm64 by the image's platform. The NuGet cache is a BuildKit cache
# mount, so a rebuild restores nothing. It is locked: the linux/amd64 and linux/arm64 builds run at once and two
# restores writing the same package folder fail (a temporary file vanishes), so BuildKit runs them one after the other.
RUN --mount=type=cache,target=/root/.nuget/packages,sharing=locked \
    set -eu; \
    case "${TARGETARCH}" in \
        amd64) rid=linux-x64 ;; \
        arm64) rid=linux-arm64 ;; \
        *) echo "unsupported TARGETARCH '${TARGETARCH}': the images are built for linux/amd64 and linux/arm64" >&2; exit 1 ;; \
    esac; \
    version_arg=""; \
    if [ -n "${VERSION}" ]; then \
        version_arg="-p:VersionPrefix=${VERSION%%-*} -p:HalcyonRelease=true"; \
        case "${VERSION}" in *-*) version_arg="${version_arg} -p:VersionSuffix=${VERSION#*-}" ;; esac; \
    fi; \
    for project in \
        simulator:src/Halcyon/Halcyon.csproj \
        userserver:src/Halcyon.UserServer/Halcyon.UserServer.csproj \
        gridserver:src/Halcyon.GridServer/Halcyon.GridServer.csproj \
        messagingserver:src/Halcyon.MessagingServer/Halcyon.MessagingServer.csproj \
        aperture:src/Halcyon.Aperture/Halcyon.Aperture.csproj \
        inventoryserver:src/Halcyon.InventoryServer/Halcyon.InventoryServer.csproj \
        offlinemessages:src/Halcyon.OfflineMessages/Halcyon.OfflineMessages.csproj \
        gridpages:src/Halcyon.GridPages/Halcyon.GridPages.csproj \
        imbridge:src/Halcyon.ImBridge/Halcyon.ImBridge.csproj \
        tools:tools/Halcyon.Admin/Halcyon.Admin.csproj \
        tools:tools/Halcyon.Database/Halcyon.Database.csproj; \
    do \
        dotnet publish "${project#*:}" -c Release -r "${rid}" --no-self-contained \
            -p:UseAppHost=false ${version_arg} -o "/out/${project%%:*}"; \
    done
# The directories the images mount or write to, owned by the image's user (the chiseled runtime has no shell to make them).
RUN mkdir -p /rootfs/config /rootfs/data /rootfs/tmp && chmod 1777 /rootfs/tmp


# The base of every runtime image: the same layers in all ten, so a node pulls them once.
FROM ${RUNTIME_IMAGE} AS runtime
ARG VERSION=
ARG REVISION=
ARG SOURCE=https://github.com/HalcyonGrid/halcyon
LABEL org.opencontainers.image.source="${SOURCE}" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${REVISION}" \
      org.opencontainers.image.licenses="BSD-3-Clause" \
      org.opencontainers.image.vendor="Halcyon" \
      org.opencontainers.image.base.name="mcr.microsoft.com/dotnet/aspnet"
# /config: private configuration, mounted read-only. /data: the one writable volume. /tmp.
# The application is in /app and the process runs as "app" (UID and GID 1654). Run with a read-only root filesystem.
COPY --from=build --chown=1654:1654 /rootfs/config /config
COPY --from=build --chown=1654:1654 /rootfs/data /data
COPY --from=build --chown=1654:1654 /rootfs/tmp /tmp
COPY LICENSE /licenses/Halcyon-LICENSE.txt
COPY ThirdPartyLicenses /licenses/ThirdPartyLicenses
ENV HALCYON_CONFIG_DIR=/config \
    HALCYON_DATA_DIR=/data \
    DOTNET_EnableDiagnostics=0
WORKDIR /app
USER 1654:1654
VOLUME ["/data"]


# ---- the simulator: one region per process --------------------------------------------------------

FROM runtime AS halcyon-simulator
COPY --from=build --chown=1654:1654 /out/simulator/ /app/
# Run-time data it reads from its working directory (what the release archives carry beside it).
COPY --chown=1654:1654 bin/assets /app/assets
COPY --chown=1654:1654 bin/inventory /app/inventory
COPY --chown=1654:1654 bin/data /app/data
COPY --chown=1654:1654 bin/Halcyon.sample.toml /app/Halcyon.sample.toml
COPY --chown=1654:1654 deploy/docker/log4net.halcyon.config /app/Halcyon.dll.config
# Region HTTP (http_listener_port) and the viewers' UDP port (internal_ip_port), by default.
EXPOSE 9000/tcp 9000/udp
ENV HALCYON_HEALTHCHECK_URL=http://127.0.0.1:9000/health/ready
HEALTHCHECK --interval=30s --timeout=5s --retries=3 --start-period=30m \
    CMD ["dotnet", "/app/Halcyon.dll", "--health-check"]
ENTRYPOINT ["dotnet", "/app/Halcyon.dll"]
CMD ["-background=true"]


# ---- the user server: login, accounts ---------------------------------------------------------------

FROM runtime AS halcyon-userserver
COPY --from=build --chown=1654:1654 /out/userserver/ /app/
COPY --chown=1654:1654 bin/inventory /app/inventory
COPY --chown=1654:1654 deploy/docker/log4net.halcyon.config /app/Halcyon.UserServer.dll.config
EXPOSE 8002/tcp
ENV HALCYON_HEALTHCHECK_URL=http://127.0.0.1:8002/health/ready
HEALTHCHECK --interval=30s --timeout=5s --retries=3 --start-period=10m \
    CMD ["dotnet", "/app/Halcyon.UserServer.dll", "--health-check"]
ENTRYPOINT ["dotnet", "/app/Halcyon.UserServer.dll"]
CMD ["-background=true"]


# ---- the grid server: the region list ---------------------------------------------------------------

FROM runtime AS halcyon-gridserver
COPY --from=build --chown=1654:1654 /out/gridserver/ /app/
COPY --chown=1654:1654 deploy/docker/log4net.halcyon.config /app/Halcyon.GridServer.dll.config
EXPOSE 8001/tcp
ENV HALCYON_HEALTHCHECK_URL=http://127.0.0.1:8001/health/ready
HEALTHCHECK --interval=30s --timeout=5s --retries=3 --start-period=10m \
    CMD ["dotnet", "/app/Halcyon.GridServer.dll", "--health-check"]
ENTRYPOINT ["dotnet", "/app/Halcyon.GridServer.dll"]
CMD ["-background=true"]


# ---- the messaging server: presence and instant messages ---------------------------------------------

FROM runtime AS halcyon-messagingserver
COPY --from=build --chown=1654:1654 /out/messagingserver/ /app/
COPY --chown=1654:1654 deploy/docker/log4net.halcyon.config /app/Halcyon.MessagingServer.dll.config
EXPOSE 8006/tcp
ENV HALCYON_HEALTHCHECK_URL=http://127.0.0.1:8006/health/ready
HEALTHCHECK --interval=30s --timeout=5s --retries=3 --start-period=10m \
    CMD ["dotnet", "/app/Halcyon.MessagingServer.dll", "--health-check"]
ENTRYPOINT ["dotnet", "/app/Halcyon.MessagingServer.dll"]
CMD ["-background=true"]


# ---- Aperture: textures and meshes for viewers, one per region host -----------------------------------

FROM runtime AS halcyon-aperture
COPY --from=build --chown=1654:1654 /out/aperture/ /app/
COPY --chown=1654:1654 bin/aperture.sample.toml /app/aperture.sample.toml
COPY --chown=1654:1654 deploy/docker/log4net.aperture.config /app/aperture.dll.config
EXPOSE 8000/tcp
ENV HALCYON_HEALTHCHECK_URL=http://127.0.0.1:8000/health/ready
HEALTHCHECK --interval=30s --timeout=5s --retries=3 --start-period=10m \
    CMD ["dotnet", "/app/aperture.dll", "--health-check"]
ENTRYPOINT ["dotnet", "/app/aperture.dll"]
# Aperture reads /config/aperture.toml.
CMD ["-config=/config/aperture.toml"]


# ---- the inventory service: the viewer's inventory capabilities (AISv3), ADR inventory/0002 --------------

FROM runtime AS halcyon-inventoryserver
COPY --from=build --chown=1654:1654 /out/inventoryserver/ /app/
# The library every user sees: the same files the simulator and the user server read, so the three agree on its IDs.
COPY --chown=1654:1654 bin/inventory /app/inventory
COPY --chown=1654:1654 bin/inventoryserver.sample.toml /app/inventoryserver.sample.toml
COPY --chown=1654:1654 deploy/docker/log4net.inventoryserver.config /app/Halcyon.InventoryServer.dll.config
# 8004: viewers (capability URLs only; publish this one). 8005: the regions' control routes and the health endpoints
# (never publish it).
EXPOSE 8004/tcp 8005/tcp
ENV HALCYON_HEALTHCHECK_URL=http://127.0.0.1:8005/health/ready
HEALTHCHECK --interval=30s --timeout=5s --retries=3 --start-period=10m \
    CMD ["dotnet", "/app/Halcyon.InventoryServer.dll", "--health-check"]
ENTRYPOINT ["dotnet", "/app/Halcyon.InventoryServer.dll"]
# It reads /config/inventoryserver.toml, and HALCYON__INVENTORYSERVER__* variables over it.


# ---- the offline message service: instant messages for agents who are not logged in, ADR 0033, brief 37 ------------
# Built on Halcyon.ServiceHost (docs/service-host.md). Internal: one port, which regions call and which is never published.

FROM runtime AS halcyon-offlinemessages
COPY --from=build --chown=1654:1654 /out/offlinemessages/ /app/
COPY --chown=1654:1654 bin/offlinemessages.sample.toml /app/offlinemessages.sample.toml
COPY --chown=1654:1654 deploy/docker/log4net.offlinemessages.config /app/Halcyon.OfflineMessages.dll.config
# 8008: the regions' calls and the health endpoints (never publish it).
EXPOSE 8008/tcp
ENV HALCYON_HEALTHCHECK_URL=http://127.0.0.1:8008/health/ready
HEALTHCHECK --interval=30s --timeout=5s --retries=3 --start-period=10m \
    CMD ["dotnet", "/app/Halcyon.OfflineMessages.dll", "--health-check"]
ENTRYPOINT ["dotnet", "/app/Halcyon.OfflineMessages.dll"]
# It reads /config/offlinemessages.toml, and HALCYON__OFFLINEMESSAGES__* variables over it.


# ---- the grid pages: splash, terms, about, help, destinations and status, ADR 0033, brief 39 -----------------------
# Built on Halcyon.ServiceHost (docs/service-host.md). Stateless (ADR 0032): run as many copies as you like behind a balancer.
# 8009 serves viewers' and browsers' requests with no token (the pages are public): publish it behind a TLS-terminating proxy.

FROM runtime AS halcyon-gridpages
COPY --from=build --chown=1654:1654 /out/gridpages/ /app/
COPY --chown=1654:1654 bin/gridpages.sample.toml /app/gridpages.sample.toml
COPY --chown=1654:1654 deploy/docker/log4net.gridpages.config /app/Halcyon.GridPages.dll.config
# 8009: the pages, the status and the health endpoints.
EXPOSE 8009/tcp
ENV HALCYON_HEALTHCHECK_URL=http://127.0.0.1:8009/health/ready
HEALTHCHECK --interval=30s --timeout=5s --retries=3 --start-period=10m \
    CMD ["dotnet", "/app/Halcyon.GridPages.dll", "--health-check"]
ENTRYPOINT ["dotnet", "/app/Halcyon.GridPages.dll"]
# It reads /config/gridpages.toml, and HALCYON__GRIDPAGES__* variables over it; the page files are read from /config/pages unless content_dir says otherwise.


# ---- the instant-message bridge: in-world IMs on a resident's phone, ADR messaging/0001, brief 41 --------------------
# Built on Halcyon.ServiceHost (docs/service-host.md). Shared-state (ADR 0032): run as many copies as you like; every copy connects to the XMPP
# server as the same component. Internal: one port, which the regions call (the offline URLs, behind a secret in the path) and which is never
# published. The XMPP server is a stock server this image does not contain (docs/in-world-messaging.md).

FROM runtime AS halcyon-imbridge
COPY --from=build --chown=1654:1654 /out/imbridge/ /app/
COPY --chown=1654:1654 bin/imbridge.sample.toml /app/imbridge.sample.toml
COPY --chown=1654:1654 deploy/docker/log4net.imbridge.config /app/Halcyon.ImBridge.dll.config
# 8011: the regions' offline URLs, the operator routes and the health endpoints (never publish it).
EXPOSE 8011/tcp
ENV HALCYON_HEALTHCHECK_URL=http://127.0.0.1:8011/health/ready
HEALTHCHECK --interval=30s --timeout=5s --retries=3 --start-period=10m \
    CMD ["dotnet", "/app/Halcyon.ImBridge.dll", "--health-check"]
ENTRYPOINT ["dotnet", "/app/Halcyon.ImBridge.dll"]
# It reads /config/imbridge.toml, and HALCYON__IMBRIDGE__* variables over it.


# ---- the tools: hc-database and halcyon-admin ----------------------------------------------------------
# Two one-shot command line tools, not servers: no health endpoint, so no HEALTHCHECK. The entry point is hc-database;
# halcyon-admin is run with: docker run --entrypoint dotnet halcyon-tools /app/halcyon-admin.dll ...

FROM runtime AS halcyon-tools
COPY --from=build --chown=1654:1654 /out/tools/ /app/
ENTRYPOINT ["dotnet", "/app/hc-database.dll"]

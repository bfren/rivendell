# syntax=docker/dockerfile:1

# Rivendell — Native AOT build on Alpine, so the binary links against musl, which the live image has too.
# Any AOT or trim warning fails the publish (TreatWarningsAsErrors in src/Directory.Build.props).
# The debug symbols are left out, because they are twice the size of the app and it doesn't need them to run (#29).
# That setting misses the other projects' .pdb files, so they are deleted, with the .xml documentation (#279).

ARG DOTNET_VERSION=11.0

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION}-alpine AS build
RUN apk add --no-cache clang build-base zlib-dev
WORKDIR /src
COPY .editorconfig Directory.Packages.props Version ./
COPY src/ src/
ARG TARGETARCH
RUN case "${TARGETARCH}" in \
        amd64) rid=linux-musl-x64 ;; \
        arm64) rid=linux-musl-arm64 ;; \
        *) echo "Unsupported architecture: ${TARGETARCH}" >&2; exit 1 ;; \
    esac \
    && dotnet publish src/Rivendell.Web/Rivendell.Web.csproj -c Release -r "${rid}" -o /out \
        -p:CopyOutputSymbolsToPublishDirectory=false \
    && rm -f /out/*.pdb /out/*.xml

# The app runs as www, as an S6 service (overlay/). This Alpine must not be older than the build stage's, because a
# binary may not run on an older musl.
FROM quay.io/bfren/alpine-s6:alpine3.25-7.1 AS final
COPY overlay/ /
COPY Version /tmp/
# The app loads libssl3 when it runs. bind-tools has dig and named-checkzone; bind has named-checkconf and rndc.
# Installing bind makes an rndc key, which would be the same for everyone who uses the image: the real one is mounted.
# Only root and named can open /etc/bind at first, so the app couldn't read that key.
# BIND's folder gets its owner here and not in ch.d, which would also take the files BIND writes there at every start.
RUN apk add --no-cache bind bind-tools libssl3 \
    && rm -f /etc/bind/rndc.key \
    && chmod 755 /etc/bind \
    && nu -c 'use bf ; bf user add www' \
    && mkdir -p /data /var/lib/rivendell/bind \
    && chown www:www /data /var/lib/rivendell/bind \
    && BF_IMAGE=rivendell BF_VERSION="$(cat /tmp/Version)" bf-install
COPY --from=build /out/ /app/
# without DOTNET_CONTENTROOT, the app looks for wwwroot in the S6 service's folder
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_CONTENTROOT=/app \
    DOTNET_RUNNING_IN_CONTAINER=true \
    Rivendell__Database=/data/rivendell.db \
    Rivendell__BindDirectory=/var/lib/rivendell/bind
VOLUME /data /var/lib/rivendell/bind

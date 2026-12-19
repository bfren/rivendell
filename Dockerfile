# syntax=docker/dockerfile:1

# Rivendell — Native AOT build on Alpine (musl), so the binary links against the libc it runs on.
# Any AOT or trim warning fails the publish (TreatWarningsAsErrors in src/Directory.Build.props).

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
    && dotnet publish src/Rivendell.Web/Rivendell.Web.csproj -c Release -r "${rid}" -o /out

FROM mcr.microsoft.com/dotnet/runtime-deps:${DOTNET_VERSION}-alpine AS final
# bind-tools has dig and named-checkzone; bind has named-checkconf and rndc.
# Installing them makes an rndc key, which would be the same for everyone who uses the image: the real one is mounted.
RUN apk add --no-cache bind bind-tools \
    && rm -f /etc/bind/rndc.key \
    && mkdir -p /data /var/lib/rivendell/bind \
    && chown "${APP_UID}" /data /var/lib/rivendell/bind
WORKDIR /app
COPY --from=build /out/ ./
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Rivendell__Database=/data/rivendell.db \
    Rivendell__BindDirectory=/var/lib/rivendell/bind
VOLUME /data /var/lib/rivendell/bind
USER ${APP_UID}
ENTRYPOINT ["./Rivendell.Web"]

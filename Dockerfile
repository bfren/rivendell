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
# dig for status checks; BIND's named-checkzone / rndc are added with the publish pipeline.
RUN apk add --no-cache bind-tools \
    && mkdir -p /data \
    && chown "${APP_UID}" /data
WORKDIR /app
COPY --from=build /out/ ./
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Rivendell__Database=/data/rivendell.db
VOLUME /data
USER ${APP_UID}
ENTRYPOINT ["./Rivendell.Web"]

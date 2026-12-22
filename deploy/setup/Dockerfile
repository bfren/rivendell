# syntax=docker/dockerfile:1

# Makes and checks the files that each machine needs (deploy/README.md). It runs once and stops, so it has no services.
# Build from the top of the repository, as for the other images.

FROM quay.io/bfren/alpine-s6:alpine3.25-7.1
COPY deploy/primary/ /setup/primary/
COPY deploy/proxy/ /setup/proxy/
COPY deploy/relay/.env.example deploy/relay/docker-compose.yml /setup/relay/
COPY deploy/wireguard/ /setup/wireguard/
COPY deploy/setup/rivendell deploy/setup/setup.nu /setup/
COPY Version /tmp/
# bind has named-checkconf, and bind-tools has tsig-keygen. The links put the files where named.conf expects them, so
# that it can be checked as BIND will read it.
RUN apk add --no-cache bind bind-tools diffutils wireguard-tools \
    && rm -rf /etc/bind/rndc.key /var/lib/bind \
    && mkdir -p /var/lib/rivendell \
    && ln -s /rivendell/v/keys /etc/bind/keys \
    && ln -s /rivendell/v/named /var/lib/bind \
    && ln -s /rivendell/v/bind /var/lib/rivendell/bind \
    && BF_IMAGE=rivendell-setup BF_VERSION="$(cat /tmp/Version)" bf-install
ENTRYPOINT ["/usr/bin/nu", "/setup/setup.nu"]

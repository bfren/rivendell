# syntax=docker/dockerfile:1

# Both ends of the tunnel (design §3.2, §3.3). Build from the top of the repository, as the compose files do.
#
#   tunnel  home: loads the firewall, then starts WireGuard. The firewall is mounted (deploy/primary/rivendell.nft)
#   relay   remote: the same, with its own firewall, the check that home answers, and home's current address

FROM quay.io/bfren/alpine-s6:alpine3.25-7.1 AS tunnel
COPY deploy/relay/tunnel/ /
COPY Version /tmp/
RUN apk add --no-cache nftables wireguard-tools \
    && BF_IMAGE=rivendell-tunnel BF_VERSION="$(cat /tmp/Version)" bf-install

FROM tunnel AS relay
COPY deploy/relay/relay/ /
COPY Version /tmp/
RUN apk add --no-cache bind-tools \
    && chmod +x /srv/address/cgi-bin/index.cgi \
    && install -m 644 /tmp/Version /srv/address/version \
    && BF_IMAGE=rivendell-relay BF_VERSION="$(cat /tmp/Version)" bf-install
ENV CHECK_EVERY=5min

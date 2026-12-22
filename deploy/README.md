# Running Rivendell

Everything needed to run Rivendell on two machines. [docs/design.md](../docs/design.md) §3 says why it is like this.

| Folder | Where | What |
|---|---|---|
| `relay/` | galadriel | The relay: WireGuard, a firewall, the check that home answers, and home's current address |
| `home/` | home | WireGuard, BIND and the app, in one container network with a firewall |
| `wireguard/` | | Example configurations for both ends of the tunnel |

Both machines need Docker with Compose, a Linux kernel with WireGuard (5.6 or later), and a checkout of this
repository at a release's tag, e.g. `v0.1.0`. The compose files use that release's images, from Quay.io, for amd64 and
arm64. `main` may already name a version that isn't released yet.

The addresses that the providers transfer from, and those that they take NOTIFY at if they are different, are in three
places, which must match: `SECONDARIES` in `relay/.env`, `AllowedIPs` in home's `wg-rivendell.conf`, and the
`secondaries` ACL in `home/named.conf`.

## 1. Images and WireGuard keys

In `relay/` on galadriel, and in `home/` at home, get the images with `docker compose pull`. On galadriel, make `.env`
first (below).

Then make a pair of WireGuard keys for each end. The first line is the private key, which never leaves its machine. At
home, the image is `rivendell-tunnel`.

```sh
docker run --rm --entrypoint sh quay.io/bfren/rivendell-relay:0.1.0 -c 'k=$(wg genkey); echo "$k"; echo "$k" | wg pubkey'
```

## 2. galadriel

In `relay/`:

1. Copy `.env.example` to `.env` and fill it in.
2. Copy `../wireguard/relay.conf.example` to `wg/wg-rivendell.conf` and fill in the keys.
3. Make root the owner of `wg/`, and let nobody else read the private key: `chown -R root:root wg`, then
   `chmod 600 wg/wg-rivendell.conf .env`. The container's root can read only its own files.
4. `docker compose up -d`.

In the Hetzner Cloud firewall, allow UDP 51820 from anywhere, TCP and UDP 53 from those addresses only,
and SSH as now. Allow nothing else over IPv6.

## 3. Home

In `home/`:

1. Copy `../wireguard/home.conf.example` to `wg/wg-rivendell.conf`, fill it in and protect it as on galadriel.
2. Make the keys. Each provider's key must have the name that the provider has in Rivendell:

   ```sh
   mkdir -p keys v/data v/bind v/named
   keygen="docker run --rm --entrypoint tsig-keygen quay.io/bfren/rivendell:0.1.0 -a hmac-sha256"
   $keygen hetzner-xfr > keys/hetzner-xfr.key
   $keygen rndc-key > keys/rndc.key
   chown root:1000 keys/*.key
   chmod 640 keys/*.key
   ```

3. `chown 1000:1000 v/data v/bind`, so that the app can write there.
4. `docker compose up -d`.
5. Add `Caddyfile.snippet` to Caddy, and join Caddy to the Docker network `rivendell`. Nothing else may join it.

Back up `v/data` (the database) and above all `v/named/keys` (the DNSSEC keys, which can't be made again). `v/bind` is
written again from the database.

In Rivendell, give each provider only the IPv4 addresses of its nameservers. The containers have no IPv6, so an IPv6
address always shows as `?`.

### The BIND image

BIND runs from `quay.io/bfren/bind`. [Its README](https://github.com/bfren/docker-bind#readme) says how it treats the
files that it is given, and what to do if it doesn't start. At each start it gives everything in `v/named` to its own
user, so keep nothing else there.

## Restarting

Use `docker compose restart wg`, not `docker restart`: BIND and the app use the WireGuard container's network, so Compose
restarts them with it. A reboot needs nothing.

## Upgrading

On each machine, check out the new release's tag, then run `docker compose pull` and `docker compose up -d`.
If you have edited `home/named.conf`, run `git stash` before the checkout and `git stash pop` after it, to keep your
changes.

## Checking a change

`./scripts/deploy-check.ps1` builds the images, runs both ends on one machine with a pretend provider, and tests them.

When `Version` changes, change the image versions in both compose files and in this file too. A test fails if they differ.

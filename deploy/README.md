# Running Rivendell

Everything needed to run Rivendell on two machines: one at home, and a remote one with a public IPv4 address, such as a
cloud server. [docs/design.md](../docs/design.md) §3 says why it is like this.

On both machines, everything goes in `/data/rivendell`:

| In `/data/rivendell` | Where | What |
|---|---|---|
| `src/` | home and remote | A checkout of this repository, which the files below are copied from |
| `docker-compose.yml` | home and remote | At home: WireGuard, BIND and the app. On the remote: the relay |
| `named.conf`, `rivendell.nft` | home | BIND's configuration and the firewall |
| `.env` | remote | The relay's settings |
| `v/` | home and remote | Everything else that is mounted in the containers: keys and data |

Do steps 1 to 12 in order. Each heading says which machine the step is on: **home** or **remote**. The later sections
are for when it is running.

Run every command in `/data/rivendell`, as your normal user. The commands that need root start with `sudo`: don't leave
it out, because the containers can't read some files unless root owns them. If your user isn't in the `docker` group,
put `sudo` before `docker` too.

## Step 1 (both): check what you need

- Both machines: Docker with Compose, and a Linux kernel with WireGuard (5.6 or later), on amd64 or arm64.
- Home: Caddy, running in Docker on the same machine, and Authentik, which logs you in. The app can't be reached from
  any other machine, so a Caddy elsewhere won't work, but Authentik can be anywhere.

The files are set up for Hetzner as the only provider. Start with that, and [add another](#adding-a-provider) once it
works.

## Step 2: write down these values

You have the first seven now. The steps that make the others say so.

| Value | What it is | Made in | Used in |
|---|---|---|---|
| **remote IP** | The remote's public IPv4 address | | 6, 10, 12 |
| **first zone** | The first domain you will add. The relay asks home for it, to check that home answers | | 9, 10, 11, 12 |
| **ntfy URL** | An [ntfy](https://ntfy.sh) topic for alerts, which refuses anyone without a token | | 10 |
| **ntfy token** | A token for that topic | | 10 |
| **provider addresses** | Hetzner's DNS servers: `213.239.242.238`, `213.133.100.103` and `193.47.99.3` | | 9, 11 |
| **host name** | Where you will open Rivendell, e.g. `rivendell.example.com` | | 8 |
| **Authentik address** | Where you log in to Authentik, e.g. `https://id.example.com` | | 8 |
| **home private key**, **home public key** | Home's WireGuard keys | 4 | 6, 10 |
| **remote private key**, **remote public key** | The remote's WireGuard keys | 5 | 6, 10 |
| **TSIG secret** | Proves to home that a request is from Hetzner | 7 | 12 |

## Step 3 (both): get the files

1. On each machine, make the folder and check out this repository into `src`. This is a release, because `main` may name
   a version that isn't released yet:

   ```sh
   sudo mkdir -p /data/rivendell
   sudo chown "$(id -u):$(id -g)" /data/rivendell
   cd /data/rivendell
   git clone --branch v0.1.0 https://github.com/bfren/rivendell.git src
   ```

2. At home, copy these files out of it:

   ```sh
   cp src/deploy/primary/* .
   ```

   You now have `docker-compose.yml`, `named.conf` (BIND's configuration), `rivendell.nft` (the firewall) and
   `Caddyfile.snippet`. None of them needs editing.

3. On the remote, copy these:

   ```sh
   cp src/deploy/relay/docker-compose.yml .
   install -m 600 src/deploy/relay/.env.example .env
   ```

## Step 4 (home): make home's keys

```sh
docker run --rm --entrypoint sh quay.io/bfren/rivendell-tunnel:0.1.0 -c '
  k=$(wg genkey)
  echo "home private key: $k"
  echo "home public key:  $(echo "$k" | wg pubkey)"'
```

It prints the **home private key** and the **home public key**.

## Step 5 (remote): make the remote's keys

Home needs the remote's public key before it can start, so make these now. The rest of the remote's set-up is in step
10.

```sh
docker run --rm --entrypoint sh quay.io/bfren/rivendell-relay:0.1.0 -c '
  k=$(wg genkey)
  echo "remote private key: $k"
  echo "remote public key:  $(echo "$k" | wg pubkey)"'
```

It prints the **remote private key** and the **remote public key**.

## Step 6 (home): fill in the tunnel's settings

1. Make the settings file, which only root can read:

   ```sh
   mkdir -p v
   sudo install -d -m 700 v/wg
   sudo install -m 600 src/deploy/wireguard/home.conf.example v/wg/wg-rivendell.conf
   ```

2. Edit it with `sudo`, e.g. `sudo nano v/wg/wg-rivendell.conf`:
   - replace `<home-private>` with the **home private key** (step 4);
   - replace `<remote-public>` with the **remote public key** (step 5);
   - replace `<remote-ipv4>` with the **remote IP** (step 2).

## Step 7 (home): make the data folders and the DNS keys

1. Make the folders, and let the app write to its own:

   ```sh
   mkdir -p v/keys v/data v/bind v/named
   sudo chown 1000:1000 v/data v/bind
   ```

2. Make Hetzner's key, and the key that the app controls BIND with:

   ```sh
   keygen="docker run --rm --entrypoint tsig-keygen quay.io/bfren/rivendell:0.1.0 -a hmac-sha256"
   $keygen hetzner-xfr > v/keys/hetzner-xfr.key
   $keygen rndc-key > v/keys/rndc.key
   sudo chown root:1000 v/keys/*.key
   sudo chmod 640 v/keys/*.key
   ```

3. Run `sudo cat v/keys/hetzner-xfr.key`. The text in quotes after `secret` is the **TSIG secret**.

## Step 8 (home): start BIND and the app

1. Start them, which also makes the Docker network `rivendell`:

   ```sh
   docker compose up -d --wait
   ```

2. Join Caddy to the network `rivendell`, as well as any that it is already on. In Caddy's own compose file, add these
   lines, where `caddy` is the name of its service:

   ```yaml
   services:
     caddy:
       networks:
         - rivendell

   networks:
     rivendell:
       external: true
   ```

   If the service has no `networks` list yet, add `- default` to it as well, or Caddy leaves the network that it is on
   now. Then run `docker compose up -d` in Caddy's folder.

   Nothing else may join this network, so don't use one that Caddy shares with other containers. Rivendell has no login
   of its own: it trusts the user name that Caddy sends once Authentik has let you in. Any other container on the
   network could send a user name itself, and change your DNS.
3. In Authentik's admin interface, add Rivendell:
   - create a *proxy provider*, in the mode "Forward auth (single application)", with `https://` and the **host name**
     (step 2) as its external host;
   - create an *application* that uses that provider;
   - bind the application to your own user. Otherwise anyone with an account in your Authentik can change your DNS.
4. Caddy asks an Authentik *outpost* whether you are logged in. Which one depends on where Authentik runs:
   - **In Docker on this machine, on a network that Caddy is on:** use the one that is built in. In Authentik, edit
     "authentik Embedded Outpost" and add the application to it. Its address is `http://authentik:9000`, where
     `authentik` is the name of Authentik's server container on that network.
   - **Anywhere else:** run an outpost beside Caddy, because one behind another proxy can't tell which application you
     want. If you already have one here, add the application to it. If not, create an outpost of type *Proxy* in
     Authentik, add the application to it and copy its token. Then add this to Caddy's own compose file:

     ```yaml
     services:
       authentik-proxy:
         image: ghcr.io/goauthentik/proxy:<version>
         networks:
           - proxy
         environment:
           - AUTHENTIK_HOST=<Authentik address>
           - AUTHENTIK_TOKEN=${AUTHENTIK_TOKEN}
         restart: unless-stopped
     ```

     Replace `<version>` with the version of your Authentik, and upgrade the two together. Replace `<Authentik address>`
     with the **Authentik address** (step 2), and `proxy` with a network that Caddy is on, but not `rivendell`. Put
     `AUTHENTIK_TOKEN=` and the token in the `.env` file beside that compose file, and run `docker compose up -d` there.
     Its address is `http://authentik-proxy:9000`.
5. Add the lines in `Caddyfile.snippet` to Caddy's configuration. Change `rivendell.example.com` to the **host name**
   (step 2), and `http://authentik:9000`, which is there twice, to the outpost's address. Then reload Caddy.
6. Open the **host name** in a browser. Authentik asks you to log in, and then Rivendell opens.

## Step 9 (home): add Hetzner and the first zone to Rivendell

1. Add a provider called Hetzner:
   - **Nameserver names** are those that Hetzner's console gives for a secondary zone;
   - **Nameserver addresses** are the IPv4 addresses of those names. The containers have no IPv6, so an IPv6 address
     always shows as `?`;
   - **Transfer addresses** and **Notify addresses** are both the **provider addresses** (step 2);
   - **TSIG key name** is `hetzner-xfr`, the name of the key that you made in step 7.
2. Add the **first zone** (step 2), and choose that provider for it. The list of zones soon shows a ✓ for home. Hetzner
   has no copy until step 12.

## Step 10 (remote): fill in the relay's settings

1. Make the tunnel's settings file, which only root can read:

   ```sh
   mkdir -p v
   sudo install -d -m 700 v/wg
   sudo install -m 600 src/deploy/wireguard/relay.conf.example v/wg/wg-rivendell.conf
   ```

2. Edit it with `sudo`, e.g. `sudo nano v/wg/wg-rivendell.conf`:
   - replace `<remote-private>` with the **remote private key** (step 5);
   - replace `<home-public>` with the **home public key** (step 4).
3. Edit `.env` (step 3):
   - `RELAY_IP` is the **remote IP** (step 2);
   - leave `SECONDARIES` as it is: it already has the **provider addresses** (step 2);
   - `CANARY_ZONE` is the **first zone** (step 2);
   - `NTFY_URL` is the **ntfy URL** and `NTFY_TOKEN` is the **ntfy token** (step 2).

## Step 11 (remote): open the firewall and start the relay

1. In the firewall in front of the machine, such as Hetzner Cloud's:
   - allow UDP 51820 from anywhere;
   - allow TCP and UDP 53 only from the **provider addresses** (step 2);
   - keep SSH as it is, and allow nothing else over IPv6.
2. Start the relay:

   ```sh
   docker compose up -d --wait
   ```

3. After half a minute, check that home answers through the tunnel, with the **first zone** (step 2) in place of
   `example.com`. It should print one line, the zone's SOA record:

   ```sh
   docker compose exec relay dig +short @10.18.7.2 -p 5353 SOA example.com
   ```

## Step 12: add the first zone to Hetzner

1. In Hetzner's console, create a *secondary* zone for the **first zone** (step 2):
   - its primary is the **remote IP** (step 2), port 53;
   - its TSIG key is `hetzner-xfr`, hmac-sha256, with the **TSIG secret** (step 7).
2. In Rivendell, the list of zones shows a ✓ for Hetzner as well once it has the latest version.

Rivendell is now running. If the domain is already in use somewhere else, [docs/design.md](../docs/design.md) §9 has the
steps to move it.

## Backups

Back up `v/data` at home (the database) and above all `v/named/keys` (the DNSSEC keys, which can't be made again).
`v/bind` is written again from the database.

## Adding a provider

Every provider must support TSIG. Its addresses, both those that it transfers from and those that it takes NOTIFY at, go
in three places, which must match:

- `SECONDARIES` in `.env`, on the remote;
- `AllowedIPs` in `v/wg/wg-rivendell.conf`, at home;
- the `secondaries` ACL in `named.conf`, at home.

Then, using a key name of its own in place of `hetzner-xfr`:

1. Allow the addresses in the remote's firewall, as in step 11.
2. Make its key, as in step 7, and add an `include` line for it to `named.conf`.
3. On the remote, run `docker compose up -d`.
4. At home, run `docker compose restart wg`.
5. Add the provider to Rivendell, as in step 9, and choose it for each zone that it should serve.
6. Add those zones at the provider, as in step 12.

## The BIND image

BIND runs from `quay.io/bfren/bind`. [Its README](https://github.com/bfren/docker-bind#readme) says how it treats the
files that it is given, and what to do if it doesn't start. At each start it gives everything in `v/named` to its own
user, so keep nothing else there.

## Restarting

Use `docker compose restart wg`, not `docker restart`: BIND and the app use the WireGuard container's network, so
Compose restarts them with it. A reboot needs nothing.

## Upgrading

1. On each machine, check out the new release, e.g. `v0.2.0`:

   ```sh
   git -C src fetch --tags
   git -C src checkout v0.2.0
   ```

2. At home, copy the new files, and see whether `named.conf` has changed. If it has, make the same changes to yours:

   ```sh
   cp src/deploy/primary/docker-compose.yml src/deploy/primary/rivendell.nft .
   diff named.conf src/deploy/primary/named.conf
   ```

3. On the remote, copy the new file, and see whether there are new settings to add to `.env`:

   ```sh
   cp src/deploy/relay/docker-compose.yml .
   diff .env src/deploy/relay/.env.example
   ```

4. On each machine, run `docker compose pull`, then `docker compose up -d`.

0.1.0 ran inside the checkout, in `deploy/home` and `deploy/relay`. To move from it, run `docker compose down` there, do
step 3, and move your files into `/data/rivendell` with `sudo mv`. `wg` and `keys` go in `v`, beside what was already in
`v`, and `.env` and `named.conf` replace the new ones. Then run `docker compose up -d`.

## Checking a change

`./scripts/deploy-check.ps1` builds the images, runs both ends on one machine with a pretend provider, and tests them.

When `Version` changes, change the image versions in both compose files and in this file too. A test fails if they
differ.

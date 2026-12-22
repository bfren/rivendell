# Running Rivendell

Everything needed to run Rivendell on two machines: one at home, and a remote one with a public IPv4 address, such as a
cloud server. [docs/design.md](../docs/design.md) §3 says why it is like this.

| Folder | Where | What |
|---|---|---|
| `relay/` | remote | The relay: WireGuard, a firewall, the check that home answers, and home's current address |
| `rivendell/` | home | WireGuard, BIND and the app, in one container network with a firewall |
| `wireguard/` | home and remote | Example configurations for both ends of the tunnel |

Do steps 1 to 12 in order. Each heading says which machine the step is on: **remote** or **home**. Run the commands as
root, and stay in the folder that the last step left you in. The later sections are for when it is running.

## Step 1 (both): check what you need

- Both machines: Docker with Compose, and a Linux kernel with WireGuard (5.6 or later), on amd64 or arm64.
- Home: Caddy and Authentik, which let you in to the app.

The files are set up for Hetzner as the only provider. Start with that, and [add another](#adding-a-provider) once it
works.

## Step 2: write down these values

You have the first four now. The steps that make the others say so.

| Value | What it is | Made in | Used in |
|---|---|---|---|
| **remote IP** | The remote's public IPv4 address | | 6, 10, 12 |
| **first zone** | The first domain you will add. The relay asks home for it, to check that home answers | | 9, 10, 11, 12 |
| **ntfy URL** | An [ntfy](https://ntfy.sh) topic for alerts, which refuses anyone without a token | | 10 |
| **ntfy token** | A token for that topic | | 10 |
| **home private key**, **home public key** | Home's WireGuard keys | 4 | 6, 10 |
| **remote private key**, **remote public key** | The remote's WireGuard keys | 5 | 6, 10 |
| **provider addresses** | The addresses that Hetzner transfers from and takes NOTIFY at | 6 | 9, 10, 11 |
| **TSIG secret** | Proves to home that a request is from Hetzner | 7 | 12 |

## Step 3 (both): get the files

Do this on each machine. It checks out a release, because `main` may name a version that isn't released yet.

```sh
git clone --branch v0.1.0 https://github.com/bfren/rivendell.git
cd rivendell/deploy
```

You are now in the `deploy` folder. `ls` should show `relay`, `rivendell` and `wireguard`.

## Step 4 (home): make home's keys

```sh
docker run --rm --entrypoint sh quay.io/bfren/rivendell-tunnel:0.1.0 -c '
  k=$(wg genkey)
  echo "home private key: $k"
  echo "home public key:  $(echo "$k" | wg pubkey)"'
```

It prints the **home private key** and the **home public key**.

## Step 5 (remote): make the remote's keys

Home needs the remote's public key before it can start, so make these now. The rest of the remote's set-up is in step 10.

```sh
docker run --rm --entrypoint sh quay.io/bfren/rivendell-relay:0.1.0 -c '
  k=$(wg genkey)
  echo "remote private key: $k"
  echo "remote public key:  $(echo "$k" | wg pubkey)"'
```

It prints the **remote private key** and the **remote public key**.

## Step 6 (home): fill in the tunnel's settings

1. From the `deploy` folder (step 3), go into the `rivendell` folder inside it, and make the settings file, which only
   root can read:

   ```sh
   cd rivendell
   install -d -m 700 v/wg
   install -m 600 ../wireguard/home.conf.example v/wg/wg-rivendell.conf
   ```

2. Edit `v/wg/wg-rivendell.conf`:
   - replace `<home-private>` with the **home private key** (step 4);
   - replace `<remote-public>` with the **remote public key** (step 5);
   - replace `<remote-ipv4>` with the **remote IP** (step 2).
3. Look at the `secondaries` list near the top of `named.conf`. These are the **provider addresses**. They are already
   Hetzner's, and already in `AllowedIPs` in the file that you have just edited, so there is nothing to change.

## Step 7 (home): make the data folders and the DNS keys

1. Make the folders, and let the app write to its own:

   ```sh
   mkdir -p v/keys v/data v/bind v/named
   chown 1000:1000 v/data v/bind
   ```

2. Make Hetzner's key, and the key that the app controls BIND with:

   ```sh
   keygen="docker run --rm --entrypoint tsig-keygen quay.io/bfren/rivendell:0.1.0 -a hmac-sha256"
   $keygen hetzner-xfr > v/keys/hetzner-xfr.key
   $keygen rndc-key > v/keys/rndc.key
   chown root:1000 v/keys/*.key
   chmod 640 v/keys/*.key
   ```

3. Run `cat v/keys/hetzner-xfr.key`. The text in quotes after `secret` is the **TSIG secret**.

## Step 8 (home): start BIND and the app

1. Start them, which also makes the Docker network `rivendell`:

   ```sh
   docker compose up -d --wait
   ```

2. Join Caddy to the network `rivendell`. Nothing else may join it.
3. Add `Caddyfile.snippet` to Caddy's configuration, change `rivendell.example.com` to the host name that you want, and
   reload Caddy.
4. Open that host name in a browser. Authentik asks you to log in, and then Rivendell opens.

## Step 9 (home): add Hetzner and the first zone to Rivendell

1. Add a provider called Hetzner:
   - **Nameserver names** are those that Hetzner's console gives for a secondary zone;
   - **Nameserver addresses** are the IPv4 addresses of those names. The containers have no IPv6, so an IPv6 address
     always shows as `?`;
   - **Transfer addresses** and **Notify addresses** are both the **provider addresses** (step 6);
   - **TSIG key name** is `hetzner-xfr`, the name of the key that you made in step 7.
2. Add the **first zone** (step 2), and choose that provider for it. The list of zones soon shows a ✓ for home. Hetzner
   has no copy until step 12.

## Step 10 (remote): fill in the relay's settings

1. From the `deploy` folder (step 3), go into the `relay` folder inside it, and make the two settings files, which only
   root can read:

   ```sh
   cd relay
   install -d -m 700 v/wg
   install -m 600 ../wireguard/relay.conf.example v/wg/wg-rivendell.conf
   install -m 600 .env.example .env
   ```

2. Edit `v/wg/wg-rivendell.conf`:
   - replace `<remote-private>` with the **remote private key** (step 5);
   - replace `<home-public>` with the **home public key** (step 4).
3. Edit `.env`:
   - `RELAY_IP` is the **remote IP** (step 2);
   - `SECONDARIES` is the **provider addresses** (step 6), with commas between them. Hetzner's are already there;
   - `CANARY_ZONE` is the **first zone** (step 2);
   - `NTFY_URL` is the **ntfy URL** and `NTFY_TOKEN` is the **ntfy token** (step 2).

## Step 11 (remote): open the firewall and start the relay

1. In the firewall in front of the machine, such as Hetzner Cloud's:
   - allow UDP 51820 from anywhere;
   - allow TCP and UDP 53 only from the **provider addresses** (step 6);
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

Back up `rivendell/v/data` (the database) and above all `rivendell/v/named/keys` (the DNSSEC keys, which can't be made
again). `rivendell/v/bind` is written again from the database.

## Adding a provider

Every provider must support TSIG. Its addresses, both those that it transfers from and those that it takes NOTIFY at, go
in three places, which must match:

- `SECONDARIES` in `relay/.env`, on the remote;
- `AllowedIPs` in `v/wg/wg-rivendell.conf`, at home;
- the `secondaries` ACL in `rivendell/named.conf`.

Then, using a key name of its own in place of `hetzner-xfr`:

1. Allow the addresses in the remote's firewall, as in step 11.
2. Make its key, as in step 7, and add an `include` line for it to `rivendell/named.conf`.
3. On the remote, in `relay/`, run `docker compose up -d`.
4. At home, in `rivendell/`, run `docker compose restart wg`.
5. Add the provider to Rivendell, as in step 9, and choose it for each zone that it should serve.
6. Add those zones at the provider, as in step 12.

## The BIND image

BIND runs from `quay.io/bfren/bind`. [Its README](https://github.com/bfren/docker-bind#readme) says how it treats the
files that it is given, and what to do if it doesn't start. At each start it gives everything in `rivendell/v/named` to
its own user, so keep nothing else there.

## Restarting

Use `docker compose restart wg`, not `docker restart`: BIND and the app use the WireGuard container's network, so
Compose restarts them with it. A reboot needs nothing.

## Upgrading

On each machine, check out the new release's tag, then run `docker compose pull` and `docker compose up -d`.
If you have edited `rivendell/named.conf`, run `git stash` before the checkout and `git stash pop` after it, to keep
your changes.

From 0.1.0, the folders must also be moved, because `rivendell/` was called `home/`, and `wg` and `keys` weren't in `v`.
Run `docker compose down` in `relay/` and in `home/` before the checkout. After it, and before `docker compose up -d`,
run these in `deploy/`:

```sh
# on the remote
mkdir -p relay/v
mv relay/wg relay/v/wg

# at home
mv home/v rivendell/v
mv home/wg rivendell/v/wg
mv home/keys rivendell/v/keys
```

## Checking a change

`./scripts/deploy-check.ps1` builds the images, runs both ends on one machine with a pretend provider, and tests them.

When `Version` changes, change the image versions in both compose files and in this file too. A test fails if they
differ.

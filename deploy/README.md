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

Do steps 1 to 13 in order. Each heading says which machine the step is on: **home** or **remote**. The later sections
are for when it is running.

Run every command in `/data/rivendell`, as your normal user. The commands that need root start with `sudo`: don't leave
it out, because the containers can't read some files unless root owns them. If your user isn't in the `docker` group,
put `sudo` before `docker` too.

## Step 1 (both): check what you need

- Both machines: Docker with Compose, and a Linux kernel with WireGuard (5.6 or later), on amd64 or arm64.
- Home: [bfren/caddy-proxy](https://github.com/bfren/docker-caddy-proxy) 2.1 or later, already running on the same
  machine. The app can't be reached from any other machine, so a proxy elsewhere won't work. If you run Caddy itself,
  see [Using Caddy directly](#using-caddy-directly) when you reach step 9.

The files are set up for Hetzner as the only provider. Start with that, and [add another](#adding-a-provider) once it
works.

## Step 2: write down these values

You have the first seven now. The steps that make the others say so.

| Value | What it is | Made in | Used in |
|---|---|---|---|
| **remote IP** | The remote's public IPv4 address | | 6, 11, 13 |
| **first zone** | The first domain you will add. The relay asks home for it, to check that home answers | | 10, 11, 12, 13 |
| **ntfy URL** | An [ntfy](https://ntfy.sh) topic for alerts, which refuses anyone without a token | | 11 |
| **ntfy token** | A token for that topic | | 11 |
| **provider addresses** | Hetzner's DNS servers: `213.239.242.238`, `213.133.100.103` and `193.47.99.3` | | 10, 12 |
| **host name** | Where you will open Rivendell, e.g. `rivendell.example.com` | | 9 |
| **password** | What you will log in to Rivendell with. Make it long, and use it for nothing else | | 9 |
| **home private key**, **home public key** | Home's WireGuard keys | 4 | 6, 11 |
| **remote private key**, **remote public key** | The remote's WireGuard keys | 5 | 6, 11 |
| **TSIG secret** | Proves to home that a request is from Hetzner | 7 | 13 |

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

   You now have `docker-compose.yml`, `named.conf` (BIND's configuration) and `rivendell.nft` (the firewall). None of
   them needs editing.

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

This also makes the Docker network `rivendell`:

```sh
docker compose up -d --wait
```

## Step 9 (home): add Rivendell to the proxy

The proxy asks for a user name and password, and tells Rivendell who you are. To log in with Authentik instead, see
[Using Authentik](#using-authentik).

Do this in the proxy's folder, which holds its `docker-compose.yml`, `ssl` and `sites`. In the commands and settings,
replace `rivendell.example.com` with the **host name** (step 2), and `me` with the user name that you want.

1. Join the proxy to the network `rivendell`, as well as any that it is already on. In its `docker-compose.yml`, add
   these lines, where `proxy` is the name of its service:

   ```yaml
   services:
     proxy:
       networks:
         - rivendell

   networks:
     rivendell:
       external: true
   ```

   If the service has no `networks` list yet, add `- default` to it as well, or it leaves the network that it is on now.
   Then run `docker compose up -d`.

   Nothing else may join this network. Rivendell has no login of its own: it trusts the user name that the proxy sends.
   Any other container on the network could send a user name itself, and change your DNS.
2. Make your user. Type the **password** (step 2) when it asks:

   ```sh
   read -rsp 'Password: ' password; echo
   docker compose exec proxy proxy-adduser me "$password"
   ```

3. Edit `ssl/conf.json` with `sudo`, and add this to `domains`. `auth` asks for the password, and `userHeader` tells
   Rivendell who you are:

   ```json
   {
     "primary": "rivendell.example.com",
     "upstream": "http://rivendell:8080",
     "auth": ["me"],
     "userHeader": "X-Authentik-Username"
   }
   ```

   If the machine can't be reached from the internet, it needs the
   [DNS challenge](https://github.com/bfren/docker-caddy-proxy#dns-challenge) to get a certificate. If that isn't your
   proxy's default, add `"challenge": "dns"` as well.
4. Load the new settings:

   ```sh
   docker compose exec proxy proxy-regenerate
   ```

5. Check that nobody can get in by sending a user name. This must print `401`. If it prints `200`, remove Rivendell from
   `ssl/conf.json` and do step 9.4 again, then look for what is missing:

   ```sh
   curl -s -o /dev/null -w '%{http_code}\n' -H 'X-Authentik-Username: forged' https://rivendell.example.com/
   ```

6. Open the **host name** in a browser. It asks for the user name and password, and then Rivendell opens. If Rivendell
   says "Error 401" instead, `userHeader` is missing, or the proxy is older than 2.1.

## Step 10 (home): add Hetzner and the first zone to Rivendell

1. Add a provider with these values, with one name or address on each line:

   | Field | Value |
   |---|---|
   | **Name** | `Hetzner` |
   | **Nameserver names** | `ns1.first-ns.de`<br>`robotns2.second-ns.de`<br>`robotns3.second-ns.com` |
   | **Nameserver addresses** | `213.239.242.238`<br>`213.133.100.103`<br>`193.47.99.3` |
   | **Transfer addresses** | The same three addresses |
   | **Notify addresses** | The same three addresses |
   | **TSIG key name** | `hetzner-xfr`, the name of the key that you made in step 7 |

   These are Hetzner's [secondary name servers](https://docs.hetzner.com/networking/dns/overview/). Leave out their IPv6
   addresses: the containers have no IPv6, so those would always show as `?`.
2. Add the **first zone** (step 2), and choose that provider for it. The list of zones soon shows a ✓ for home. Hetzner
   has no copy until step 13.

## Step 11 (remote): fill in the relay's settings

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

## Step 12 (remote): open the firewall and start the relay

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

## Step 13: add the first zone to Hetzner

1. In Hetzner's console, create a *secondary* zone for the **first zone** (step 2):
   - its primary is the **remote IP** (step 2), port 53;
   - its TSIG key is `hetzner-xfr`, hmac-sha256, with the **TSIG secret** (step 7).
2. In Rivendell, the list of zones shows a ✓ for Hetzner as well once it has the latest version.

Rivendell is now running. If the domain is already in use somewhere else, [docs/design.md](../docs/design.md) §9 has the
steps to move it.

## Using Authentik

This gives you single sign-on, and two-factor login if your Authentik asks for it. Do it in place of steps 9.2 to 9.6.

1. In Authentik's admin interface:
   - create a *proxy provider*, in the mode "Forward auth (single application)", with `https://` and the **host name**
     (step 2) as its external host;
   - create an *application* that uses that provider;
   - bind the application to your own user. Otherwise anyone with an account in your Authentik can change your DNS.
2. The proxy asks an Authentik *outpost* whether you are logged in. Which one depends on where Authentik runs:
   - **In Docker on this machine, on a network that the proxy is on:** use the one that is built in. In Authentik, edit
     "authentik Embedded Outpost" and add the application to it. The **outpost address** is `authentik:9000`, where
     `authentik` is the name of Authentik's server container on that network.
   - **Anywhere else:** run an outpost beside the proxy, because one behind another proxy can't tell which application
     you want. If you already have one here, add the application to it. If not, create an outpost of type *Proxy* in
     Authentik, add the application to it and copy its token. In the proxy's folder, add `AUTHENTIK_TOKEN=` and the
     token to `.env`, and add this to `docker-compose.yml`:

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
     with the address that you log in to, e.g. `https://id.example.com`, and `proxy` with a network that the proxy is
     on, but not `rivendell`. The **outpost address** is `authentik-proxy:9000`.
3. In the proxy's folder, add the routes that ask Authentik. Do this before the next step, because without them
   Rivendell would believe any user name that a browser sent:

   ```sh
   sudo install -d -o 1000 -g 1000 sites/rivendell.example.com.d
   sudo install -m 644 /data/rivendell/src/deploy/proxy/caddy-proxy-authentik.json \
       sites/rivendell.example.com.d/10-authentik.json
   ```

   If the **outpost address** isn't `authentik:9000`, change it in both places in the new file, e.g.:

   ```sh
   sudo sed -i 's/authentik:9000/authentik-proxy:9000/' sites/rivendell.example.com.d/10-authentik.json
   ```

4. Do step 9.3, but leave out `auth` and `userHeader`.
5. Run `docker compose up -d`, then do steps 9.4 to 9.6. The check in step 9.5 should print `302`, which sends the
   browser to Authentik.

## Using Caddy directly

If you run Caddy itself and not bfren/caddy-proxy, do this for step 9:

1. Join Caddy's container to the network `rivendell`, as in step 9.1. Nothing else may join it.
2. Add the lines in `src/deploy/proxy/Caddyfile` to your Caddyfile. Change `rivendell.example.com` to the **host name**
   (step 2), `me` to the user name that you want, and `<hash>` to what `caddy hash-password` prints for the **password**
   (step 2).

   To use Authentik, do steps 1 and 2 of [Using Authentik](#using-authentik), then add
   `src/deploy/proxy/Caddyfile-authentik` instead. Change the host name, and `authentik:9000`, which is there twice, to
   the **outpost address**.
3. Reload Caddy, then do steps 9.5 and 9.6.

## Backups

Back up `v/data` at home (the database) and above all `v/named/keys` (the DNSSEC keys, which can't be made again).
`v/bind` is written again from the database.

## Adding a provider

Get the first provider working up to step 13 before you add another. These steps add
[Hurricane Electric](https://dns.he.net), which is free. For another provider, which must support TSIG, change the
addresses, and `he-xfr`, the name of its key.

Do them in order. If a zone uses the provider before BIND has its key, BIND refuses the new settings for every zone, and
Rivendell shows ✗ for home.

1. Home, in `/data/rivendell`: make the key. The last command prints it, and the text in quotes after `secret` is the
   **new TSIG secret**:

   ```sh
   docker run --rm --entrypoint tsig-keygen quay.io/bfren/rivendell:0.1.0 -a hmac-sha256 he-xfr \
       | sudo tee v/keys/he-xfr.key > /dev/null
   sudo chown root:1000 v/keys/he-xfr.key
   sudo chmod 640 v/keys/he-xfr.key
   sudo cat v/keys/he-xfr.key
   ```

2. Home: edit `named.conf`:
   - below the line for `hetzner-xfr.key`, add `include "/etc/bind/keys/he-xfr.key";`
   - add `216.218.130.2; 216.218.133.2;` to the `secondaries` list near the top, before its `}`.
3. Home: check `named.conf`. This must end with `OK`. If it says that a key is not defined, look at steps 1 and 2 again:

   ```sh
   docker compose run --rm --no-deps --entrypoint named-checkconf bind /etc/bind/named.conf && echo OK
   ```

4. Home: edit `v/wg/wg-rivendell.conf` with `sudo`, and add `, 216.218.130.2/32, 216.218.133.2/32` to the end of the
   `AllowedIPs` line. Then load both files:

   ```sh
   docker compose restart wg
   ```

5. Remote: allow TCP and UDP 53 from `216.218.130.2` and `216.218.133.2` in the firewall.
6. Remote, in `/data/rivendell`: add `,216.218.130.2,216.218.133.2` to the end of the `SECONDARIES` line in `.env`. Then
   load it:

   ```sh
   docker compose up -d
   ```

7. In Rivendell, add the provider, with one name or address on each line:

   | Field | Value |
   |---|---|
   | **Name** | `Hurricane Electric` |
   | **Nameserver names** | `ns1.he.net`<br>`ns2.he.net`<br>`ns3.he.net`<br>`ns4.he.net`<br>`ns5.he.net` |
   | **Nameserver addresses** | `216.218.130.2`<br>`216.218.131.2`<br>`216.218.132.2`<br>`216.66.1.2`<br>`216.66.80.18` |
   | **Transfer addresses** | `216.218.133.2` |
   | **Notify addresses** | `216.218.130.2` |
   | **TSIG key name** | `he-xfr` |

8. Choose it for one zone. After a minute, the list of zones should still show a ✓ for home.
9. Add that zone at the provider as a secondary, or "slave", zone. Its primary is the **remote IP** (step 2), and its
   TSIG key is `he-xfr`, hmac-sha256, with the **new TSIG secret**.

Nobody has tried Hurricane Electric with Rivendell yet, so use a spare domain first, and check that:

- its page for adding a zone names the same two addresses, `ns1.he.net` for NOTIFY and `slave.dns.he.net` for transfers.
  Which does which comes from [its forum](https://forums.he.net/?topic=4371), where the answers differ;
- it accepts an hmac-sha256 key;
- it takes the zone before the registrar lists its nameservers. Some users say that it doesn't;
- it copies changes soon enough. It was said in 2019 to ignore NOTIFY for a zone that changes every hour or more.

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

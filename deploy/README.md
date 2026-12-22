# Running Rivendell

Everything needed to run Rivendell on two machines: one at home, and a remote one with a public IPv4 address, such as a
cloud server. [docs/design.md](../docs/design.md) §3 says why it is like this.

On both machines, everything goes in `/data/rivendell`, and a helper there, `./rivendell`, makes the files and checks
them. It never replaces a key or a setting, so you can stop it with Ctrl+C and run it again.

Do the steps in order. Each heading says which machine it is for: **home** or **remote**. If anything goes wrong, run
`./rivendell check` on both machines: it says what is wrong and what to do about it.

If your user isn't in the `docker` group, put `sudo` before `docker` and `./rivendell`.

## Step 1: get these ready

- **Both machines:** Docker with Compose, and Linux 5.6 or later, on amd64 or arm64.
- **Home:** [bfren/caddy-proxy](https://github.com/bfren/docker-caddy-proxy) 2.1 or later, running on the same machine.
  If you run Caddy itself, see [Using Caddy directly](#using-caddy-directly) when you reach step 4.
- **Remote:** its public IPv4 address, with these ports open to it:

  | Port | From |
  |---|---|
  | UDP 51820 | anywhere |
  | TCP 53 and UDP 53 | anywhere: the relay answers only your DNS providers |

  Open them in the **cloud provider's** firewall. If the machine is behind NAT, as in Azure, forward all three to its
  private address too. ufw makes no difference, because Docker opens its ports ahead of it. Nothing needs opening or
  forwarding at home.
- **Alerts:** an [ntfy](https://ntfy.sh) topic that refuses anyone without a token, and a token for it.
- **A domain to start with.** Use a spare one. If it is in use, leave its nameservers alone at the registrar until step
  6.

## Step 2 (both): make the files

Do this on both machines at once, because each asks for a key that the other prints.

**Home:**

```sh
sudo install -d -o "$(id -u)" -g "$(id -g)" /data/rivendell
cd /data/rivendell
docker run --rm -it --network host -v /data/rivendell:/rivendell \
    quay.io/bfren/rivendell-setup:0.1.0 home
```

**Remote:** the same, but with `remote` as the last word:

```sh
sudo install -d -o "$(id -u)" -g "$(id -g)" /data/rivendell
cd /data/rivendell
docker run --rm -it --network host -v /data/rivendell:/rivendell \
    quay.io/bfren/rivendell-setup:0.1.0 remote
```

## Step 3 (both): start

On each machine:

```sh
docker compose up -d --wait
```

Then, at **home**:

```sh
./rivendell check
```

It must say `the tunnel is up`. If it doesn't, nothing after this will work, so do what it says first. This also made
the Docker network `rivendell`, which the next step needs.

## Step 4 (home): add Rivendell to the proxy

The proxy asks for a user name and password, and tells Rivendell who you are. To log in with Authentik instead, see
[Using Authentik](#using-authentik).

Do this in the proxy's folder, which holds its `docker-compose.yml`, `ssl` and `sites`. In the commands and settings,
replace `rivendell.example.com` with the address that you want to open Rivendell at, which is the **host name** below,
and `me` with the user name that you want.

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
2. Make your user. Type a long password, which you use for nothing else, when it asks:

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
   `ssl/conf.json` and do step 4.4 again, then look for what is missing:

   ```sh
   curl -s -o /dev/null -w '%{http_code}\n' -H 'X-Authentik-Username: forged' https://rivendell.example.com/
   ```

6. Open the **host name** in a browser. It asks for the user name and password, and then Rivendell opens. If Rivendell
   says "Error 401" instead, `userHeader` is missing, or the proxy is older than 2.1.

## Step 5 (home): add a DNS provider and your domain

For Hetzner, with your own domain:

```sh
./rivendell provider hetzner example.com
```

It makes a key, then prints two lists, which say what to enter in each box. Do them in this order:

1. **In Rivendell,** add the provider under **Providers**, from the first list. Then add the domain under **Zones**, and
   choose that provider for it. If the domain is in use, add all its records as well: there is an import page for them.
2. **On the remote,** wait a minute, then run `./rivendell check`. It must say `home answers for` your domain, or the
   provider can't copy it.
3. **At Hetzner,** add the domain as a secondary zone, from the second list.
4. **At home,** wait five minutes, then run `./rivendell check`. It must say `a provider copied a zone`.

For Hurricane Electric as well, which is free, let it in on the **remote** first:

```sh
./rivendell provider hurricane
```

Then do the same for it at **home**, and choose it for the domain as well as Hetzner:

```sh
./rivendell provider hurricane example.com
```

## Step 6: change the nameservers

At your registrar, list the nameservers of the providers that have copied the zone, and no others. If the domain is in
use, check first that every record is in Rivendell. [docs/design.md](../docs/design.md) §9 has the full steps for moving
one.

## Using Authentik

This gives you single sign-on, and two-factor login if your Authentik asks for it. Do it in place of steps 4.2 to 4.6.

1. In Authentik's admin interface:
   - create a *proxy provider*, in the mode "Forward auth (single application)", with `https://` and the **host name**
     as its external host;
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
   docker run --rm --entrypoint cat quay.io/bfren/rivendell-setup:0.1.0 /setup/proxy/caddy-proxy-authentik.json \
       | sudo tee sites/rivendell.example.com.d/10-authentik.json > /dev/null
   ```

   If the **outpost address** isn't `authentik:9000`, change it in both places in the new file, e.g.:

   ```sh
   sudo sed -i 's/authentik:9000/authentik-proxy:9000/' sites/rivendell.example.com.d/10-authentik.json
   ```

4. Do step 4.3, but leave out `auth` and `userHeader`.
5. Run `docker compose up -d`, then do steps 4.4 to 4.6. The check in step 4.5 should print `302`, which sends the
   browser to Authentik.

## Using Caddy directly

If you run Caddy itself and not bfren/caddy-proxy, do this for step 4:

1. Join Caddy's container to the network `rivendell`, as in step 4.1. Nothing else may join it.
2. Add the lines in [`proxy/Caddyfile`](proxy/Caddyfile) to your Caddyfile. Change `rivendell.example.com` to the
   address that you want to open Rivendell at, `me` to the user name that you want, and `<hash>` to what
   `caddy hash-password` prints for a long password.

   To use Authentik, do steps 1 and 2 of [Using Authentik](#using-authentik), then add
   [`proxy/Caddyfile-authentik`](proxy/Caddyfile-authentik) instead. Change the host name, and `authentik:9000`, which
   is there twice, to the **outpost address**.
3. Reload Caddy, then do steps 4.5 and 4.6.

## Backups

Back up `v/data` at home (the database) and above all `v/named/keys` (the DNSSEC keys, which can't be made again).
`v/bind` is written again from the database.

## Adding a zone or a provider

**Another zone:** do steps 5 and 6 again for it. Hetzner and Hurricane Electric want a different key for each zone, and
a provider in Rivendell has one key, so each zone gets its own entry under **Providers**, such as "Hetzner for
example.com".

**Another provider,** which must support TSIG:

1. Remote: let it in, with every address that it transfers from or takes NOTIFY at:

   ```sh
   ./rivendell provider 192.0.2.1,192.0.2.2
   ```

2. Home: make its key. If the provider chooses the name, use that one:

   ```sh
   ./rivendell provider its-key-name
   ```

3. Add it to Rivendell and choose it for the zone, then add the zone at the provider.

## The BIND image

BIND runs from `quay.io/bfren/bind`. [Its README](https://github.com/bfren/docker-bind#readme) says how it treats the
files that it is given, and what to do if it doesn't start. At each start it gives everything in `v/named` to its own
user, so keep nothing else there.

## Restarting

Use `docker compose restart wg`, not `docker restart`: BIND and the app use the WireGuard container's network, so
Compose restarts them with it. A reboot needs nothing.

## Upgrading

Open this page in the new release, and run this on each machine. It has that release's version in it:

```sh
cd /data/rivendell
docker run --rm -it --network host -v /data/rivendell:/rivendell \
    quay.io/bfren/rivendell-setup:0.1.0 upgrade
docker compose pull
docker compose up -d --wait
./rivendell check
```

It replaces every file but `.env`, and keeps your keys and settings. If a file was different, the old one is beside it
as `*.old`.

0.1.0 ran inside a checkout, in `deploy/home` and `deploy/relay`. To move from it, run `docker compose down` there and
make `/data/rivendell` as in step 2. Move your files into it with `sudo mv`: `docker-compose.yml`, `named.conf` and
`.env` at the top, and `wg` and `keys` in `v`, beside what was already in `v`. Then upgrade as above.

## Checking a change

`./scripts/deploy-check.ps1` builds the images, runs both ends on one machine with a pretend provider, and tests them.

When `Version` changes, change the image versions in both compose files, `setup/rivendell` and this file too. A test
fails if they differ.

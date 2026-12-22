# Running Rivendell

Everything needed to run Rivendell on two machines: one at home, and a remote one with a public IPv4 address, such as a
cloud server. [docs/design.md](../docs/design.md) §3 says why it is like this.

On both machines, everything goes in `/data/rivendell`, and a helper there, `./rivendell`, makes the files and checks
them. It never replaces a key or a setting, so you can stop it with Ctrl+C and run it again.

Do the steps in order. Each says where to do it, such as **Home, terminal**. If anything goes wrong, run
`./rivendell check` on both machines: it says what is wrong and what to do about it.

If your user isn't in the `docker` group, put `sudo` before `docker` and `./rivendell`.

## Step 1: get these ready

- **Both machines:** Docker with Compose, and Linux 5.6 or later, on amd64 or arm64.
- **Home:** [bfren/caddy-proxy](https://github.com/bfren/docker-caddy-proxy) 2.1 or later, running on the same machine.
  Caddy itself works too: steps 4 and 5 say what to do differently.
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
  7.

## Step 2: make the files

Do this on both machines at once, because each asks for a key that the other prints.

**Home, terminal:**

```sh
sudo install -d -o "$(id -u)" -g "$(id -g)" /data/rivendell
cd /data/rivendell
docker run --rm -it --network host -v /data/rivendell:/rivendell \
    quay.io/bfren/rivendell-setup:0.1.0 home
```

**Remote, terminal:** the same, but with `remote` as the last word:

```sh
sudo install -d -o "$(id -u)" -g "$(id -g)" /data/rivendell
cd /data/rivendell
docker run --rm -it --network host -v /data/rivendell:/rivendell \
    quay.io/bfren/rivendell-setup:0.1.0 remote
```

## Step 3: start

**Home, terminal,** and **remote, terminal:**

```sh
docker compose up -d --wait
```

**Home, terminal:**

```sh
./rivendell check
```

It must say `the tunnel is up`. If it doesn't, nothing after this will work, so do what it says first. This also made
the Docker network `rivendell`, which the next step needs.

## Step 4: connect the proxy to Rivendell

**Home, terminal,** in the folder of your proxy.

Rivendell is reached through your proxy, so the proxy must be on the Docker network `rivendell`, as well as any that it
is already on. In the `docker-compose.yml` of bfren/caddy-proxy, or of Caddy if you run that itself, add these lines,
where `proxy` is the name of its service:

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
Then run `docker compose up -d` in that folder.

Nothing else may join this network. Rivendell has no login of its own: it trusts the user name that the proxy sends. Any
other container on the network could send a user name itself, and change your DNS.

## Step 5: set up the login

**Home, terminal,** in the folder of your proxy.

This sets up bfren/caddy-proxy to ask for a user name and password. For anything else, do one of these instead, then go
to step 6:

- [Using Authentik](#using-authentik), with bfren/caddy-proxy
- [Using Caddy directly](#using-caddy-directly), with a password or Authentik

Do this in the folder of bfren/caddy-proxy, which holds its `docker-compose.yml`, `ssl` and `sites`. Replace
`rivendell.example.com` with the address that you want to open Rivendell at, and `me` with the user name that you want.

1. Make your user. Type a long password, which you use for nothing else, when it asks:

   ```sh
   read -rsp 'Password: ' password; echo
   docker compose exec proxy proxy-adduser me "$password"
   ```

2. Edit `ssl/conf.json` with `sudo`, and add this to `domains`. `auth` asks for the password, and `userHeader` tells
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
3. Load the new settings:

   ```sh
   docker compose exec proxy proxy-regenerate
   ```

4. Check that nobody can get in by sending a user name. This must print `401`:

   ```sh
   curl -s -o /dev/null -w '%{http_code}\n' -H 'X-Authentik-Username: forged' https://rivendell.example.com/
   ```

   If it prints `200`, anyone can get in. Remove Rivendell from `ssl/conf.json` and load the settings again, then look
   for what is missing.
5. **In your browser:** open the address. It asks for the user name and password, and then Rivendell opens. If Rivendell
   says "Error 401" instead, `userHeader` is missing, or bfren/caddy-proxy is older than 2.1.

## Step 6: add your domain and a DNS provider

Do one of these, or both one after the other. Replace `example.com` with your domain. Each step starts with where to do
it. One provider is enough to try Rivendell, but use two for a domain that matters, so that it still works if one fails.

### Hetzner

1. **Home, terminal:** make the key. This prints two lists, "In Rivendell" and "At Hetzner". Keep them on screen.

   ```sh
   ./rivendell provider hetzner example.com
   ```

2. **Rivendell, in your browser:** under **Providers**, add Hetzner from the first list.
3. **Rivendell, in your browser:** under **Zones**, add your domain, and choose Hetzner for it. If the domain is in use,
   use **Import a zone** instead, to bring in its records.
4. **Remote, terminal:** wait a minute, then run this. Don't go on until it says `home answers for` your domain.

   ```sh
   ./rivendell check
   ```

5. **Hetzner's website:** add your domain as a secondary zone, from the second list.
6. **Home, terminal:** wait five minutes, then run this. It must say `a provider copied a zone with the key`, and the
   key name from the first list.

   ```sh
   ./rivendell check
   ```

### Hurricane Electric

1. **Remote, terminal:** let its servers in. Hetzner's are let in already, which is why it has no step like this.

   ```sh
   ./rivendell provider hurricane
   ```

2. **Home, terminal:** make the key. This prints two lists, "In Rivendell" and "At Hurricane Electric". Keep them on
   screen.

   ```sh
   ./rivendell provider hurricane example.com
   ```

3. **Rivendell, in your browser:** under **Providers**, add Hurricane Electric from the first list.
4. **Rivendell, in your browser:** under **Zones**, edit your domain, and choose Hurricane Electric as well as any
   provider that it has. If your domain isn't there yet, add it or import it.
5. **Remote, terminal:** wait a minute, then run this. Don't go on until it says `home answers for` your domain.

   ```sh
   ./rivendell check
   ```

6. **Hurricane Electric's website:** add your domain as a slave, from the second list.
7. **Home, terminal:** wait ten minutes, then run this. It must say `a provider copied a zone with the key`, and the key
   name from the first list.

   ```sh
   ./rivendell check
   ```

## Step 7: change the nameservers

**Your registrar's website:** list the nameservers of the providers that have copied the zone, and no others. If the
domain is in use, check first that every record is in Rivendell. [docs/design.md](../docs/design.md) §9 has the full
steps for moving one.

## Using Caddy directly

This is for Caddy itself, and not bfren/caddy-proxy. Do it in place of step 5, once Caddy has joined the network in step
4.

1. Add one of these to your Caddyfile, and change `rivendell.example.com` to the address that you want to open Rivendell
   at:
   - **With a password:** [`proxy/Caddyfile`](proxy/Caddyfile). Change `me` to the user name that you want, and `<hash>`
     to what `caddy hash-password` prints for a long password that you use for nothing else.
   - **With Authentik:** [`proxy/Caddyfile-authentik`](proxy/Caddyfile-authentik). Do
     [Set up Authentik](#set-up-authentik) first, then change `authentik:9000`, which is there twice, to the **outpost
     address**.
2. Reload Caddy.
3. Check that nobody can get in by sending a user name. This must print `401` with a password, or `302` with Authentik:

   ```sh
   curl -s -o /dev/null -w '%{http_code}\n' -H 'X-Authentik-Username: forged' https://rivendell.example.com/
   ```

   If it prints `200`, anyone can get in. Take the lines out of your Caddyfile and reload Caddy, then compare them with
   the example.
4. Open the address in a browser and log in.

## Using Authentik

This gives you single sign-on, and two-factor login if your Authentik asks for it. Do both parts in place of step 5. In
all of it, replace `rivendell.example.com` with the address that you want to open Rivendell at.

### Set up Authentik

1. In Authentik's admin interface:
   - create a *proxy provider*, in the mode "Forward auth (single application)", with `https://` and the address
     that you want to open Rivendell at as its external host;
   - create an *application* that uses that provider;
   - bind the application to your own user. Otherwise anyone with an account in your Authentik can change your DNS.
2. The proxy asks an Authentik *outpost* whether you are logged in. Which one depends on where Authentik runs:
   - **In Docker on this machine, on a network that the proxy is on:** use the one that is built in. In Authentik, edit
     "authentik Embedded Outpost" and add the application to it. The **outpost address** is `authentik:9000`, where
     `authentik` is the name of Authentik's server container on that network.
   - **Anywhere else:** run an outpost beside the proxy, because one behind another proxy can't tell which application
     you want. If you already have one here, add the application to it. If not, create an outpost of type *Proxy* in
     Authentik, add the application to it and copy its token. In the folder of your proxy, add `AUTHENTIK_TOKEN=` and
     the token to `.env`, and add this to `docker-compose.yml`:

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
     Run `docker compose up -d` to start it.

### Set up bfren/caddy-proxy

Do this in the folder of bfren/caddy-proxy.

1. Add the routes that ask Authentik. Do this first, because without them Rivendell would believe any user name that a
   browser sent:

   ```sh
   sudo install -d -o 1000 -g 1000 sites/rivendell.example.com.d
   docker run --rm --entrypoint cat quay.io/bfren/rivendell-setup:0.1.0 /setup/proxy/caddy-proxy-authentik.json \
       | sudo tee sites/rivendell.example.com.d/10-authentik.json > /dev/null
   ```

   If the **outpost address** isn't `authentik:9000`, change it in both places in the new file, e.g.:

   ```sh
   sudo sed -i 's/authentik:9000/authentik-proxy:9000/' sites/rivendell.example.com.d/10-authentik.json
   ```

2. Edit `ssl/conf.json` with `sudo`, and add this to `domains`:

   ```json
   {
     "primary": "rivendell.example.com",
     "upstream": "http://rivendell:8080"
   }
   ```

   If the machine can't be reached from the internet, it needs the
   [DNS challenge](https://github.com/bfren/docker-caddy-proxy#dns-challenge) to get a certificate. If that isn't your
   proxy's default, add `"challenge": "dns"` as well.
3. Load the new settings:

   ```sh
   docker compose exec proxy proxy-regenerate
   ```

4. Check that nobody can get in by sending a user name. This must print `302`, which sends the browser to Authentik:

   ```sh
   curl -s -o /dev/null -w '%{http_code}\n' -H 'X-Authentik-Username: forged' https://rivendell.example.com/
   ```

   If it prints `200`, anyone can get in. Remove Rivendell from `ssl/conf.json` and load the settings again, then look
   at the routes.
5. Open the address in a browser. Authentik asks you to log in, and then Rivendell opens.

## Backups

Back up `v/data` at home (the database) and above all `v/named/keys` (the DNSSEC keys, which can't be made again).
`v/bind` is written again from the database.

## Adding a zone or a provider

**Another zone:** do steps 6 and 7 again for it. Hetzner and Hurricane Electric want a different key for each zone, and
a provider in Rivendell has one key, so each zone gets its own entry under **Providers**, such as "Hetzner for
example.com".

**Another provider,** which must support TSIG:

1. **Remote, terminal:** let it in, with every address that it transfers from or takes NOTIFY at:

   ```sh
   ./rivendell provider 192.0.2.1,192.0.2.2
   ```

2. **Home, terminal:** make its key. If the provider chooses the name, use that one:

   ```sh
   ./rivendell provider its-key-name
   ```

3. **Rivendell, in your browser:** add it under **Providers**, and choose it for the zone.
4. **The provider's website:** add the zone as a secondary.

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
make `/data/rivendell` as in step 2. Move your files into it with `sudo mv`: `named.conf` from home and `.env` from
the remote at the top, and `wg` and `keys` in `v`, beside what was already in `v`. Leave `compose.yml` behind, because
upgrading makes a new `docker-compose.yml`. Then upgrade as above.

## Checking a change

`./scripts/deploy-check.ps1` builds the images, runs both ends on one machine with a pretend provider, and tests them.

When `Version` changes, change the image versions in both compose files, `setup/rivendell` and this file too. A test
fails if they differ.

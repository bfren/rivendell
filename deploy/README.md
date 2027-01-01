# Running Rivendell

> [!IMPORTANT]
> Read this page at the tag of the [latest release](https://github.com/bfren/rivendell/releases), and not on
> `main`, which may name images that aren't published yet.

Everything needed to run Rivendell on two machines: one at home, and a remote one with a public IPv4 address, such as a
cloud server. [docs/design.md](../docs/design.md) says why it is like this.

When you finish, the tunnel between the two is up, you log in to Rivendell through your proxy, and your providers serve
your first domain.

**Already running it?** See how to [upgrade](../README.md#upgrade).

**Set it up:**

1. [Get these ready](#step-1-get-these-ready)
2. [Make the files](#step-2-make-the-files)
3. [Start](#step-3-start)
4. [Connect the proxy to Rivendell](#step-4-connect-the-proxy-to-rivendell)
5. [Set up the login](#step-5-set-up-the-login), or [use Caddy directly](#using-caddy-directly) or
   [use Authentik](#using-authentik)
6. [Add your domain and a DNS provider](#step-6-add-your-domain-and-a-dns-provider)
7. [Change the nameservers](#step-7-change-the-nameservers)

**Look something up:** [The proxy's secret](#the-proxys-secret) - [Alerts](#alerts) - [Backups](#backups) -
[Moving a domain that is in use](#moving-a-domain-that-is-in-use) -
[Certificates for DDNS names](#certificates-for-ddns-names) -
[Adding a zone or a provider](#adding-a-zone-or-a-provider) -
[The BIND image](#the-bind-image) - [Settings](#settings) - [Restarting](#restarting) - [Upgrading](#upgrading)

On both machines, everything goes in one folder, and a helper there, `./rv`, makes the files and checks them. It never
replaces a key or a setting, so you can stop it with Ctrl+C and run it again. On its own, `./rv` lists its commands.
These steps use `/data/rivendell`, but any folder works: run every command in it.

Do the steps in order. Each says where to do it, such as **Home, terminal**. If anything goes wrong, run
`./rv check` on both machines: it says what is wrong and what to do about it. Its last line says whether everything works.

If your user isn't in the `docker` group, put `sudo` before `docker` and `./rv`.

## Step 1: get these ready

- **Both machines:** Docker with Compose, and Linux 5.6 or later, on amd64 or arm64.
- **Home:** [bfren/caddy-proxy](https://github.com/bfren/docker-caddy-proxy) 2.1.3 or later, running on the same
  machine. Caddy itself works too: steps 4 and 5 say what to do differently.
- **Remote:** its public IPv4 address, with these ports open to it:

  | Port | From |
  |---|---|
  | UDP 51820 | anywhere |
  | TCP 53 and UDP 53 | anywhere: the relay answers only your DNS providers |

  Open them in the **cloud provider's** firewall. If the machine is behind NAT, as in Azure, forward all three to its
  private address too. ufw makes no difference, because Docker opens its ports ahead of it. Nothing needs opening or
  forwarding at home.
- **Alerts, if you want them:** an [ntfy](https://ntfy.sh) topic that refuses anyone without a token, and a token for
  it. Both machines ask for them, and can use the same ones. To have none, press Enter. [Alerts](#alerts) says what is
  sent, and what to do if the topic's address is `http` and not `https`.
- **A domain to start with.** Use a spare one. If it is in use, leave its nameservers alone at the registrar until a
  step in Rivendell says to change them (step 6).

## Step 2: make the files

Do this on both machines at once, because each asks for a key that the other prints.

**Home, terminal:**

```sh
sudo install -d -o "$(id -u)" -g "$(id -g)" /data/rivendell
cd /data/rivendell
docker run --rm -it --network host -v "$PWD:/rivendell" \
    quay.io/bfren/rivendell-setup:0.12.0 home
```

**Remote, terminal:** the same, but with `remote` as the last word:

```sh
sudo install -d -o "$(id -u)" -g "$(id -g)" /data/rivendell
cd /data/rivendell
docker run --rm -it --network host -v "$PWD:/rivendell" \
    quay.io/bfren/rivendell-setup:0.12.0 remote
```

## Step 3: start

**Home, terminal,** and **remote, terminal:**

```sh
docker compose up -d --wait
```

**Home, terminal:**

```sh
./rv check
```

It must say `the tunnel is up`. If it doesn't, nothing after this will work, so do what it says first. This also made
the Docker network `rivendell`, which the next step needs.

If you set up alerts, test them on **both** machines, because each sends its own:

```sh
./rv alerts test
```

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

Nothing else should join this network. Rivendell has no login of its own: it trusts the user name that the proxy sends,
with a secret that only the two know, which step 5 gives to the proxy.

## Step 5: set up the login

**Home, terminal,** in the folder of your proxy.

This sets up bfren/caddy-proxy to ask for a user name and password. For anything else, do one of these instead, then go
to step 6:

- [Using Authentik](#using-authentik), with bfren/caddy-proxy
- [Using Caddy directly](#using-caddy-directly), with a password or Authentik

Replace `rivendell.example.com` with the address that you want to open Rivendell at, and `me` with the user name that
you want. `conf.json` is in the folder that your proxy's `docker-compose.yml` mounts at `/ssl`.

1. Make your user. Type a long password, which you use for nothing else, when it asks:

   ```sh
   read -rsp 'Password: ' password; echo
   docker compose exec proxy proxy-adduser me "$password"
   ```

2. Give the proxy [Rivendell's secret](#the-proxys-secret).
3. Edit `conf.json` with `sudo`, and add this to `domains`. `auth` asks for the password, and `userHeader` tells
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

5. Check that nobody can get in by sending a user name. This must print `401`:

   ```sh
   curl -s -o /dev/null -w '%{http_code}\n' -H 'X-Authentik-Username: forged' https://rivendell.example.com/
   ```

   If it prints `200`, anyone can get in. Remove Rivendell from `conf.json` and load the settings again, then look
   for what is missing.
6. **In your browser:** open the address. It asks for the user name and password, and then Rivendell opens. If Rivendell
   says "You're not logged in" instead, `userHeader` or the secret is missing or wrong, or bfren/caddy-proxy is older
   than 2.1.

   The menu shows who you are logged in as. There is no log out button: the browser remembers the password, usually until
   you close all of its windows.

## Step 6: add your domain and a DNS provider

One provider is enough to try Rivendell, but use two for a domain that matters, so that it still works if one fails.

**Rivendell, in your browser:**

1. Under **Providers**, add Hetzner, Hurricane Electric or both. There is nothing to fill in for them. For one that
   isn't listed, choose **Other** and enter its nameservers and addresses.

   1984 and FreeDNS (afraid.org) are listed too, but they don't support TSIG, the key that proves who is asking.
   **They are less safe:** if someone takes over the remote, they could copy your zones, or send the provider false ones
   and so change any record. The same goes for any other provider that you set to not support TSIG.
2. Under **Zones**, add your domain, and tick the providers for it. If the domain is in use, use **Import a zone**
   instead, to bring in its records.
3. On the zone's page, open **Settings**. Under the settings are steps for each provider, with what to paste at its
   website and a button to copy each value. Do them in order. Rivendell has already told BIND, and made a key
   for this zone at that provider if it supports TSIG.

If you use Hurricane Electric for a domain that is in use, set up another provider first, and do step 7 for it.
Hurricane Electric refuses a zone until its nameservers are listed at your registrar, and they can't answer until it has
copied the zone. The other provider answers meanwhile.

Some of the steps are commands, to run in a **terminal** at home or on the remote, as each says.

## Step 7: change the nameservers

The steps in Rivendell say when to do this for each provider, with its nameservers to copy.

- **Hurricane Electric:** list its nameservers **before** you add the zone there, then add the zone straight away. Until
  you do, they can't answer for it, and anyone with an account there could add it and answer falsely. If you are refused
  with "You must delegate to one or more of the slave nameservers", wait and try again: it can take a day or so to see
  the change. It can also take up to an hour to start answering after it copies a zone.
- **Any other provider:** wait until the zone's status is green for it in Rivendell, and then list its nameservers.

If your registrar allows only a few nameservers, untick the others under **Nameservers** in the zone's **Settings**.
Rivendell then leaves them out of the zone's NS records and of the steps. Their providers still copy the zone.

**Your registrar's website:** if the domain has a DS record, even a spare one, remove that first and wait for it to
age out, which can take a day or two. If the domain is in use, check that every record is in Rivendell before you change
its nameservers. When you list the first provider's, remove those of the old host.
[Moving a domain that is in use](#moving-a-domain-that-is-in-use) has the full order.

**Rivendell, in your browser:** when you have finished, the zone's status is green for each provider and for the
registrar.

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

   In either, change `<secret>` to [Rivendell's secret](#the-proxys-secret).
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

Do this in the folder of bfren/caddy-proxy. `conf.json` is in the folder that its `docker-compose.yml` mounts at `/ssl`.

1. Add the routes that ask Authentik. Do this first, because without them Rivendell would believe any user name that a
   browser sent:

   ```sh
   site=rivendell.example.com
   docker run --rm --entrypoint cat quay.io/bfren/rivendell-setup:0.12.0 /setup/proxy/caddy-proxy-authentik.json \
       | docker compose exec -T proxy sh -c '
       mkdir -p "/sites/$0.d"
       cat > "/sites/$0.d/10-authentik.json"
       chown -R 1000:1000 "/sites/$0.d"' "$site"
   ```

   If the **outpost address** isn't `authentik:9000`, change it in both places in the new file, e.g.:

   ```sh
   docker compose exec proxy sed -i 's/authentik:9000/authentik-proxy:9000/' "/sites/$site.d/10-authentik.json"
   ```

2. Give the proxy [Rivendell's secret](#the-proxys-secret).
3. Edit `conf.json` with `sudo`, and add this to `domains`:

   ```json
   {
     "primary": "rivendell.example.com",
     "upstream": "http://rivendell:8080"
   }
   ```

   If the machine can't be reached from the internet, it needs the
   [DNS challenge](https://github.com/bfren/docker-caddy-proxy#dns-challenge) to get a certificate. If that isn't your
   proxy's default, add `"challenge": "dns"` as well.
4. Load the new settings:

   ```sh
   docker compose exec proxy proxy-regenerate
   ```

5. Check that nobody can get in by sending a user name. This must print `302`, which sends the browser to Authentik:

   ```sh
   curl -s -o /dev/null -w '%{http_code}\n' -H 'X-Authentik-Username: forged' https://rivendell.example.com/
   ```

   If it prints `200`, anyone can get in. Remove Rivendell from `conf.json` and load the settings again, then look
   at the routes.
6. Open the address in a browser. Authentik asks you to log in, and then Rivendell opens.

## The proxy's secret

Rivendell lets nobody in until your proxy sends it the secret that is in Rivendell's `.env`.

### With bfren/caddy-proxy

**Home, terminal,** in the folder of your proxy:

1. Update the proxy:

   ```sh
   docker compose pull
   docker compose up -d
   ```

2. Set this to the address that you open Rivendell at:

   ```sh
   site=rivendell.example.com
   ```

3. Give the proxy the secret. If Rivendell isn't in `/data/rivendell`, change that first:

   ```sh
   sudo sed -n 's/^PROXY_SECRET=//p' /data/rivendell/.env | docker compose exec -T proxy sh -c '
       read -r secret && [ -n "$secret" ] || { echo "No secret found, so nothing was changed"; exit 1; }
       umask 077
       mkdir -p "/sites/$0.d"
       echo "{\"handle\":[{\"handler\":\"headers\",\"request\":{\"set\":{\"X-Rivendell-Secret\":[\"$secret\"]}}}]}" \
           > "/sites/$0.d/20-secret.json"
       chown -R 1000:1000 "/sites/$0.d"
       echo "Saved the secret for $0"' "$site"
   ```

4. Load it:

   ```sh
   docker compose exec proxy proxy-regenerate
   ```

If you are setting Rivendell up, go back to the step that you came from. If you have changed the secret, open Rivendell:
it lets you in again.

### With Caddy itself

1. In Rivendell's folder, show the secret:

   ```sh
   sudo grep PROXY_SECRET= .env
   ```

2. In your Caddyfile, add this inside `reverse_proxy`, as in the [examples](proxy), with the secret in place of
   `<secret>`:

   ```
   header_up X-Rivendell-Secret <secret>
   ```

3. Let nobody else read the Caddyfile, and reload Caddy.

### To change it

1. In Rivendell's folder, empty `PROXY_SECRET` in `.env`, then run `./rv home` and `docker compose up -d --wait`.
2. Do the steps above for your proxy again.

## Alerts

Each is sent once, and another says when it is right again.

| From | When |
|---|---|
| The remote | Home has stopped answering |
| Home | A provider has been out of date, or hasn't served a zone, for 4 hours. This can be one that isn't set up yet |
| Home | BIND hasn't been told about a change, or hasn't loaded the latest zone file, for 10 minutes |
| Home | A provider's nameserver hasn't answered home, about any zone, for 4 hours. Only its IPv4 addresses are looked at, because home has no IPv6 |
| Home | None of the providers' nameservers has answered home for 4 hours, so home may be offline. This is sent in place of one for each nameserver, and also when there is only one nameserver |
| Home | Home has had no [backup](#backups) for 36 hours |

If a provider or BIND doesn't answer home, that doesn't show whether it is out of date, so no alert says that it is.
Restarting Rivendell starts the times again, except for backups, and can repeat an alert.

While none of the nameservers answers, nothing is known about any one of them. So a nameserver that still doesn't answer
once others do gets its own alert 4 hours after that. If home is offline, its alert can't reach ntfy either: it is sent
when home is back, if the nameservers haven't answered by then.

To change where a machine sends them, run `./rv alerts` there. Give no topic to send none. Without alerts on the remote,
nobody is told when home stops answering. The providers go on serving their copies until those expire, so you might not
notice for days.

To test them, run `./rv alerts test` on each machine, or use the buttons on the status page. ntfy accepting an alert
doesn't mean that it reached your phone, so check that it arrived. The page can ask the remote for one test a minute.

### A topic over plain HTTP

The topic's address must start with `https://`. Over `http://` the token goes unencrypted with every alert, and anyone
on the way can read it and use it. So `./rv` takes no such topic, `./rv check` reports one as a problem, and neither
the app nor the relay starts with one.

If your ntfy is on your own network and has only `http`, allow it on each machine that sends to it: set
`NTFY_ALLOW_HTTP=true` in `.env` there, then run `./rv alerts` to give the topic, or `docker compose up -d --wait` if it
is there already. Only `true` turns it on. `./rv check` then says in a note that it is on.

## Backups

Home backs itself up every day at 23:00 and before each upgrade, and keeps each backup for 28 days. A backup is complete:
the database, `.env`, every key, and the Compose, BIND, firewall and tunnel files. Rivendell goes on running meanwhile.

- **To make one now:** `./rv backup`, in Rivendell's folder.
- **To see them:** open **Backups** in Rivendell, which says why each was made, and has the commands to restore and delete
  it.
- **To restore one:** `./rv restore 2026-12-26-2300`, with the name of yours.
- **To delete one:** `./rv delete 2026-12-26-2300`. It asks if you are sure, because this can't be undone.

The time is in the time zone `BF_TZ` in `.env`. To keep backups for longer or shorter, set `BACKUP_KEEP_FOR` there: a
number and then `hr`, `day` or `wk`, with no space, such as `14day` or `8wk`. If it is empty or invalid, `28day` is used
instead. The newest 7 are always kept, however old they are.

`./rv restore` stops Rivendell, backs up what is there now, puts everything back and starts it again. Changes made since
then are lost, but are in the backup that it has just made. If you changed a zone's key at a provider since then, enter the
restored one there: the zone's settings show it.

### Keep a copy somewhere else

Backups go in `v/backup`, on the same disk as Rivendell, so **losing the disk loses them too**. Copy them to another
disk or machine, with `sudo`, because only root can open them. A backup of the whole server does that.

Keep them as safe as a password. They hold every key, and someone with a zone's key who also controls the remote could
give that provider false records.

### Restore onto a new machine

1. Install Docker, make a folder for Rivendell, as in [step 2](#step-2-make-the-files), and go to it.
2. With your own name and place for the backup:

   ```sh
   name=2026-12-26-2300
   sudo mkdir -p v/backup
   sudo cp -a "/path/to/your/copies/$name" v/backup/
   sudo cp -a "v/backup/$name/.env" "v/backup/$name/rv" "v/backup/$name/docker-compose.yml" .
   sudo ./rv restore "$name"
   ```
3. [Connect the proxy](#step-4-connect-the-proxy-to-rivendell) again, if it is new too.

### The remote

It has no daily backup, because it holds no DNS data, only its tunnel key and settings. `./rv upgrade` backs it up first,
and `./rv backup` and `./rv restore` work there too, but Rivendell's page lists only home's. If you lose the machine, set
up a new one with [steps 1 to 3](#step-1-get-these-ready).

## Moving a domain that is in use

Steps 6 and 7 say how to do each part. This is the order, which matters:

1. Note what updates the domain's records at the old host, if anything does.
2. If the domain has a DS record, remove it at the registrar, and wait for it to age out.
3. Import the zone into Rivendell, and set up the first provider. This can't be Hurricane Electric.
4. When that provider is green, compare its answers with the old host's, with `dig`.
5. At the registrar, change the nameservers to that provider's **only**. Wait for the old ones to age out, which often
   takes a day.
6. Set up the second provider.
7. Tick DDNS on the records that something updated at the old host, and stop whatever did that. Then see
   [below](#certificates-for-ddns-names).
8. Delete the zone at the old host, and **never before step 5 is done**: 1984 FreeDNS warns that any other user can
   claim a deleted zone whose nameservers are still theirs.

## Certificates for DDNS names

The remote decides which address DDNS publishes. If someone took it over, they could point a name at their own server
and get a certificate for it. To stop that, add a CAA record to each zone that has DDNS records, with the ID of your ACME
account:

```
@  CAA  0 issue "letsencrypt.org; validationmethods=dns-01; accounturi=https://acme-v02.api.letsencrypt.org/acme/acct/<id>"
```

- **Every certificate in the zone must then use the DNS challenge and that account.** With bfren/caddy-proxy, set
  `BF_PROXY_ACME_CHALLENGE=dns`, or `"challenge": "dns"` for each domain. A name whose certificate comes from elsewhere
  needs a CAA record of its own.
- **Each host name needs an `_acme-challenge` CNAME** in Rivendell, to a zone that Hetzner hosts as primary (the proxy's
  `BF_PROXY_DNS_OVERRIDE_ZONE`). The proxy makes the challenge records there, because it can't write to
  Rivendell's zones.
- **If the proxy's ACME account is replaced,** change the `accounturi` too, or renewals fail.

## Adding a zone or a provider

Do steps 6 and 7 again. Each zone has a key of its own at each provider that supports TSIG, which Rivendell makes when
you tick the provider. If you untick it, or remove the zone, the key is deleted at once, and ticking it again makes a
new one.

To stop using a provider for every zone, open it under **Providers** and use **Delete**. That page says what to do first
at the registrar, and afterwards at the provider and on the remote.

## The BIND image

BIND runs from `quay.io/bfren/bind`. [Its README](https://github.com/bfren/docker-bind#readme) says how it treats the
files that it is given, and what to do if it doesn't start. At each start it gives everything in `v/named` to its own
user, so keep nothing else there.

## Settings

Zones and providers are set up in Rivendell itself. Everything else is in `.env`, in Rivendell's folder on each machine.
`./rv` fills it in, and an upgrade keeps your settings. If you edit it yourself, run `docker compose up -d --wait`
afterwards.

| Setting | Machine | What it is | How to change it |
|---|---|---|---|
| `RIVENDELL_ROLE` | both | Which machine this is: `home` or `remote` | Don't |
| `RIVENDELL_VERSION` | both | The version of Rivendell | [`./rv upgrade VERSION`](../README.md#upgrade) |
| `BF_BIND_VERSION` | home | The version of the BIND image | An upgrade does it |
| `REMOTE_IP` | home | The remote's public IPv4 address | [These steps](#if-the-remotes-address-changes) |
| `PROXY_SECRET` | home | What your proxy sends to show that a request came through it | [These steps](#to-change-it) |
| `RELAY_IP` | remote | The remote's own IPv4 address, which behind NAT isn't its public one | Edit `.env` |
| `SECONDARIES` | remote | The providers' addresses that the relay lets in | `./rv provider` adds one. To remove one, edit `.env`. The status page in Rivendell says if they are wrong, and what to do |
| `NTFY_URL` | both | The ntfy topic for [alerts](#alerts). If empty, that machine sends none | `./rv alerts` |
| `NTFY_TOKEN` | both | The token for that topic, which it needs | `./rv alerts` |
| `NTFY_ALLOW_HTTP` | both | `true` allows a topic [over plain HTTP](#a-topic-over-plain-http), on your own network. The default is `false` | Edit `.env` |
| `BF_TZ` | home | The time zone of the daily backup. The default is `Europe/London` | Edit `.env` |
| `BACKUP_KEEP_FOR` | both | How long [backups](#backups) are kept: a number and then `hr`, `day` or `wk`, with no space, such as `14day` or `8wk`. The default is `28day` | Edit `.env` |

Two more settings, at home, are environment variables of the app:

| Variable | Default | What it is |
|---|---|---|
| `Rivendell__BindAlertAfter` | `00:10:00` | How long BIND can be behind before an alert is sent |
| `Rivendell__UserHeader` | `X-authentik-username` | The header that your proxy puts the user's name in. It must replace any that a browser sends |

To set one, put it in `docker-compose.override.yml`, which an upgrade never touches, then run
`docker compose up -d --wait`:

```yaml
services:
  app:
    environment:
      - Rivendell__BindAlertAfter=00:30:00
```

### If the remote's address changes

1. **Home, terminal,** in Rivendell's folder: change the address in `Endpoint`, with `sudo`, in
   `v/wg/wg-rivendell.conf`. Then run:

   ```sh
   ./rv home
   docker compose up -d --wait
   docker compose restart wg
   ./rv check
   ```

2. **Rivendell, in your browser:** make a new key for each zone at Hetzner, in the zone's **Settings**, because the name
   of the old one has the old address in it.
3. **Each provider's website:** change the address of the primary server for each zone, and at Hetzner the key as well.

## Restarting

Use `docker compose restart wg`, not `docker restart`: BIND and the app use the WireGuard container's network, so
Compose restarts them with it. A reboot needs nothing.

## Upgrading

The steps are in the [main README](../README.md#upgrade).

On each machine, `./rv upgrade` gets the new images first, so if that fails, nothing has changed. Then it stops
Rivendell, backs up, replaces the files, starts the new version and checks it. Home stops before changing anything if the
remote needs upgrading first. If the remote doesn't say which version it has, home asks you, and in a script you say so
with `--remote-upgraded`. Either stops before it backs up, and starts the old version again, if alerts go to
[a topic over plain HTTP](#a-topic-over-plain-http) that isn't allowed.

It writes one line for each step, and all that Docker said if a step fails. `./rv upgrade VERSION --verbose` always
shows that, and what is different in the files.

### What it replaces

- **`.env`** has the versions, which it changes, and your settings, which it keeps. It makes the file private,
  because the ntfy token and [the proxy's secret](#the-proxys-secret) are in it, and makes the secret if there is none. Don't change a version there yourself,
  because each needs its own version of the other files.
- **`docker-compose.yml`, `named.conf`, `rivendell.nft` and `rv`** are Rivendell's. The remote has only the first and
  the last. It replaces those that the release changes, and leaves the old one beside it as `*.old`. With
  `--verbose`, it shows what is different in all but `rv`.
- **`v/wg/wg-rivendell.conf`**, at home, is the tunnel's settings. It keeps the keys and the remote's address and port in
  it, and replaces the rest in the same way if it differs, so make any other changes of your own again. It doesn't show
  what is different, because of the keys.
- **`docker-compose.override.yml`** is for changes of your own to `docker-compose.yml`, which Docker Compose
  [adds to it](https://docs.docker.com/compose/how-tos/multiple-compose-files/merge/). It never touches this.

### Going back

Each upgrade makes a [backup](#backups) first, and says what it is called. To go back to the old version, restore it:

```sh
./rv restore 2026-12-26-2200
```

That puts back everything, because a new version can change the database. Changes made since then are lost. For the same
reason, `./rv upgrade` refuses an older version.

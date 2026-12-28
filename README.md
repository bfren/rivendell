# <picture><source media="(prefers-color-scheme: dark)" srcset="docs/logo/logo-dark.svg"><img src="docs/logo/logo-light.svg" alt="Rivendell" height="64"></picture>

Self-host your DNS safely at home, and publish it to public nameservers.

[Releases](https://github.com/bfren/rivendell/releases) - [Deployment guide](deploy/README.md) -
[Design](docs/design.md) - [Development](docs/development.md)

## Introduction

**Rivendell is a web app for managing DNS records with [BIND](https://www.isc.org/bind/).** Your authoritative DNS
records live at home, not in someone else's control panel.

Your server stays hidden, like the valley that Rivendell is named after. It publishes your records to DNS providers, such
as Hetzner and Hurricane Electric, whose public nameservers keep a copy and answer for your domains. **You keep control of
your records, and your domains go on working when home is offline.**

**You open no ports at home.** Rivendell starts an encrypted WireGuard tunnel to a small relay on a remote machine, such
as a cloud server, and the providers copy your records through that.

When you change a record, Rivendell checks it, updates BIND, and shows you when every provider has the new version.

![The records of example.com in Rivendell, grouped by type, each with buttons to edit and delete it](docs/records.png)

It might suit you if:

- you already run a server at home;
- you want more than one DNS provider for a domain, and to change a record in only one place;
- you have names that must follow your home's changing IP address;
- you want a history of your DNS records, and a way to undo a mistake.

It won't suit you if you need accounts or permissions for several people, or can't get a second machine with a
public IPv4 address for the relay.

> [!NOTE]
> Versions before 1.0 may change without notice, so read the [release notes](https://github.com/bfren/rivendell/releases)
> before you upgrade. Rivendell can't sign zones with DNSSEC yet ([#122](https://github.com/bfren/rivendell/issues/122)).

## Features

- **Records of any type,** with guided fields for the common ones. Every change is checked before it is published.
- **Several providers for each domain.** The details of Hetzner, Hurricane Electric, 1984 and FreeDNS (afraid.org) are
  built in, and you can add others. Rivendell shows the steps for setting your domain up at each, with what to paste.
- **Import** of a domain that you already have, from a zone file, with a choice of which records to bring in.
- **History** of every published version of a domain's records, with what changed and a way to restore it.
- **Dynamic DNS:** the records that you choose follow your home's IPv4 address.
- **Status** of your own server, each provider and the registrar, for every domain.
- **Alerts** through [ntfy](https://ntfy.sh) when home stops answering or a provider is out of date.
- **Backups** of everything, every day and before each upgrade, and one command to restore one.
- **One helper,** `./rv`, which makes the keys and settings, finds what is wrong, and upgrades.

## How it works

There are two machines: one at home, with Rivendell and [BIND](https://www.isc.org/bind/), the DNS server that has your
records, and a remote one with a public address, which only passes packets on.

```mermaid
flowchart TB
    you([You]) --> proxy
    subgraph home [Home]
        proxy["Your proxy,<br>which logs you in"] --> app[Rivendell] --> bind["BIND,<br>your DNS server"]
    end
    subgraph remote [Remote machine]
        relay[Relay]
    end
    bind <-->|WireGuard| relay
    relay <-->|copies of your records| providers["Nameserver providers<br>for your domains"]
    world([Everyone else]) -->|DNS queries| providers
```

1. You change a record in Rivendell, which checks it and tells BIND.
2. BIND tells your providers that there is a new version.
3. Each provider asks the remote for it. The relay there passes the packets to home through a WireGuard tunnel, and
   BIND answers.
4. The providers answer the world's queries. Those never reach your home.

The tunnel is started from home, so you open no ports there. The relay holds no DNS data, and lets in only the providers
that you choose. [docs/design.md](docs/design.md) says why it is like this, and what someone could do who took over the
remote.

## Deploy

You need:

- **at home,** a machine with Docker, and a reverse proxy that can ask for a login:
  [bfren/caddy-proxy](https://github.com/bfren/docker-caddy-proxy) or Caddy itself;
- **a remote machine** with Docker and a public IPv4 address;
- **a domain,** preferably a spare one to start with.

Both machines need Linux 5.6 or later, on amd64 or arm64. The [deployment guide](deploy/README.md) has every step:

1. [Get everything ready](deploy/README.md#step-1-get-these-ready), including the ports to open on the remote.
2. [Make the files](deploy/README.md#step-2-make-the-files) on both machines, and [start](deploy/README.md#step-3-start).
3. [Connect your proxy](deploy/README.md#step-4-connect-the-proxy-to-rivendell) and
   [set up the login](deploy/README.md#step-5-set-up-the-login).
4. [Add your domain and a provider](deploy/README.md#step-6-add-your-domain-and-a-dns-provider), then
   [change its nameservers](deploy/README.md#step-7-change-the-nameservers).

If the domain is in use, read [the order to move it in](deploy/README.md#moving-a-domain-that-is-in-use) first.

## Use

Open Rivendell at the address that you gave it in your proxy. It calls a domain and its records a *zone*, as DNS does.

### Add a domain

1. Under **Providers**, use **Add a provider** if you haven't added any.
2. Under **Zones**, use **Add a zone** for a new domain. For one that has records somewhere else, use **Import a zone**:
   paste its zone file, look at the preview, untick any records that you don't want, and use **Import**.
3. On the zone's page, open **Settings**, and follow the steps there for each provider.

### Change its records

On the zone's page, use **Add a record**, or **Edit** or **Delete** beside one that is there. Leave **Name** empty for the
domain itself, or type only the first part, such as `www`. When you save, the change is published straight away. If
something is wrong, Rivendell says what, and publishes nothing.

### Point a name at your home

Add an A record, and tick **Use my home IP address (DDNS)**. Rivendell fills in the address, looks for a new one every
minute, and changes the record when it finds one.

### See whether a change has reached everyone

The list of zones, and each zone's page, have a mark for your own server (**Home**), the registrar and each provider:

| Mark | Meaning |
|---|---|
| ✓ | Up to date. For the registrar, it lists the right nameservers |
| ! | Out of date, or not all of the provider's nameservers are up to date. For the registrar, it lists different nameservers |
| ✗ | The server answers, but doesn't have the zone |
| ? | Not known, because it hasn't been checked or didn't answer |

The zone's page says more about each. Even when all are up to date, other people can see an old record until its TTL has
passed.

### Undo a mistake

On the zone's page, open **History**. **Changes** shows what each version changed, and **Restore** puts back the records
of an older one.

### See what has happened

**Activity** lists what has changed across all your zones. **Status** shows whether everything between your home and the
providers is working, and can send a test alert.

## Upgrade

Choose a version from the [releases](https://github.com/bfren/rivendell/releases), which say what has changed. Do these
in Rivendell's folder on each machine, the remote first, with that version in place of `VERSION`:

1. **Remote, terminal:**

   ```sh
   ./rv upgrade VERSION
   ```

   At the end, its check waits for home for up to three minutes. Go on to the next step meanwhile, even if it says that
   the tunnel is down.
2. **Home, terminal:** the same command. If it asks whether you have already upgraded the remote, say yes. It ends with a
   check, which must say `Everything here works`.
3. **Remote, terminal:** `./rv check example.com`, with one of your domains. It must say
   `home answers for example.com`.

Your providers go on answering for your domains meanwhile. See also
[what an upgrade replaces](deploy/README.md#what-it-replaces) and [how to go back](deploy/README.md#going-back).

## Settings

Zones and providers are set up in Rivendell itself. Everything else is in `.env`, in Rivendell's folder on each machine.
`./rv` fills it in, and an upgrade keeps your settings. If you edit it yourself, run `docker compose up -d --wait`
afterwards.

| Setting | Machine | What it is | How to change it |
|---|---|---|---|
| `RIVENDELL_ROLE` | both | Which machine this is: `home` or `remote` | Don't |
| `RIVENDELL_VERSION` | both | The version of Rivendell | [`./rv upgrade VERSION`](#upgrade) |
| `BF_BIND_VERSION` | home | The version of the BIND image | An upgrade does it |
| `REMOTE_IP` | home | The remote's public IPv4 address | [These steps](#if-the-remotes-address-changes) |
| `PROXY_SECRET` | home | What your proxy sends to show that a request came through it | [These steps](deploy/README.md#to-change-it) |
| `RELAY_IP` | remote | The remote's own IPv4 address, which behind NAT isn't its public one | Edit `.env` |
| `SECONDARIES` | remote | The providers' addresses that the relay lets in | `./rv provider` adds one. To remove one, edit `.env`. The status page in Rivendell says if they are wrong, and what to do |
| `NTFY_URL` | both | The ntfy topic for [alerts](deploy/README.md#alerts). If empty, that machine sends none | `./rv alerts` |
| `NTFY_TOKEN` | both | The token for that topic, which it needs | `./rv alerts` |
| `NTFY_ALLOW_HTTP` | both | `true` allows a topic [over plain HTTP](deploy/README.md#a-topic-over-plain-http), on your own network. The default is `false` | Edit `.env` |
| `BF_TZ` | home | The time zone of the daily backup. The default is `Europe/London` | Edit `.env` |
| `BACKUP_KEEP_FOR` | both | How long [backups](deploy/README.md#backups) are kept, such as `14day`. The default is `28day` | Edit `.env` |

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

## Troubleshooting

Start with this, in Rivendell's folder on both machines:

```sh
./rv check
```

It looks at the files, the containers and the tunnel, and says what to do about each problem. Put the first one right,
then run it again. The status page in Rivendell shows whether the tunnel, BIND and the zones are working.

### The tunnel is down

Usually UDP 51820 doesn't reach the remote. Allow it in the cloud provider's firewall, and forward it if the machine is
behind NAT. If that is right, compare the two public keys that `./rv check` shows on each machine: they must be the same
pair.

### Rivendell says "You're not logged in"

Your proxy isn't sending a user name, or [Rivendell's secret](deploy/README.md#the-proxys-secret), or the secret is
wrong. This also happens if you open Rivendell without going through the proxy.

### A provider is out of date, or can't copy a zone

Run `./rv check` at home. It says whether a provider asked in the last 30 minutes, and why BIND refused it, such as for a
wrong key. If none has asked, the relay may not be letting it in: `./rv check` on the remote lists the addresses that it
allows, and the zone's **Settings** page has the command to run there that adds the provider's.

### A container isn't running

`./rv check` names it. To see why it stopped, run this with that name in place of `app`:

```sh
docker compose logs --tail 30 app
```

### An alert doesn't arrive

Run `./rv alerts test` on each machine, because each sends its own. If it says `Sent`, ntfy has accepted the alert, so
look at the topic and at your phone's settings.

### An upgrade went wrong

If it stopped before replacing any files, nothing has changed. Otherwise, [go back](deploy/README.md#going-back) to the
backup that it made first.

If none of this helps, [open an issue](https://github.com/bfren/rivendell/issues) with what `./rv check` says. Leave out
your keys and `.env`.

## FAQs

### What happens if home or the remote goes down?

Your domains go on working. The providers serve their copies for up to 28 days, but changes and dynamic DNS wait until
both machines are back. [The design](docs/design.md#when-something-fails) lists what each failure does.

### Do I need two providers?

One is enough to try it. Use two for a domain that matters, so that it still works if one of them fails.

### Which providers can I use?

Any that can copy a domain from your own DNS server, which they often call *secondary DNS*. Hetzner, Hurricane Electric
and 1984 have been tried with a real zone, but FreeDNS (afraid.org) hasn't yet. Choose one that supports TSIG, a key
that proves who is asking, because one that doesn't is
[less safe](deploy/README.md#step-6-add-your-domain-and-a-dns-provider).

### Do I have to open a port at home?

No. Home starts the tunnel, and only the remote needs open ports.

### Can I use a proxy other than Caddy?

There are steps only for bfren/caddy-proxy and Caddy, with a password or Authentik. Another could work if it asks for a
login, replaces the user name header in every request, sends the secret in `X-Rivendell-Secret`, and joins the Docker
network `rivendell`.

### Why is there no log out button?

The login belongs to your proxy, and a browser can't reliably be made to forget a password.

### Does dynamic DNS work with IPv6?

No, only IPv4. You can still add AAAA records yourself, and the providers serve your zones over both.

### What should I back up?

Nothing at home by hand: it backs up everything each day, and before each upgrade. But the backups are on the same disk, so
[keep a copy somewhere else](deploy/README.md#keep-a-copy-somewhere-else).

## Development

[docs/development.md](docs/development.md) says how to build, run and test Rivendell.

## Licence

> [MIT](https://mit.bfren.dev/2026)

## Copyright

> Copyright (c) 2026 [bfren](https://bfren.dev) (unless otherwise stated)

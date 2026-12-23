# Rivendell — design

*Draft 4 — 20 December 2026, and kept up to date since. A feature that isn't built yet has the version that will bring it in brackets, such as (v1.1): §10 lists them.*

Rivendell is a small, self-hosted web interface for managing authoritative DNS zones. Its zone editor works much like 1984 FreeDNS. The zones live on a **hidden primary** BIND server on the home network, which also signs them. They are served to the world only by external secondary providers (Hetzner and a second one, §3.5). Those providers reach home through a public relay that forwards packets and holds no DNS data of its own. The relay runs on a cloud server or any other machine with a public IPv4 address, called **the remote** here.

Like the Hidden Valley, the source of truth is never visible from outside. Only its messengers are.

### Changes since draft 3

- The app runs on **Merlin** in v1, not v2 ([#47](https://github.com/bfren/rivendell/issues/47), §4.11).

From a security review of the relay ([#34](https://github.com/bfren/rivendell/issues/34)):

- **Every provider must support TSIG** (§3.5). 1984 is no longer a fixed choice: it can be used only if it turns out to support it.
- Home runs WireGuard, BIND and the app in **one container network of their own**, with a firewall. Nothing is published on the home host (§3.2).
- The relay runs **only as a container**, limits UDP, and loads its rules before the tunnel (§3.3).
- The health check tests for a real answer, and ntfy needs a token (§3.3).
- The home IP comes from the relay, **inside the tunnel**, instead of a public endpoint (§5.1).

### Changes since draft 2

- Stack decided (§4.1): htmx 4 + Tabler, Native AOT from day one, plain ADO.NET on SQLite.
- Sassy is explicitly **v2**.
- Delivery is re-cut into **v1 / v1.1 / v2** (§10), with v1 being the minimum needed to move domains off their current host.

### Changes since draft 1

- Signing now happens **at home**, with a signature policy tuned to outlast the secondaries' SOA expire.
- The remote is reduced to **WireGuard + nftables + a health check**. It runs no BIND and holds no zones or keys.
- Home BIND listens **only on the tunnel address, port 5353**.
- Migration steps are generic, not tied to a specific domain.

---

## 1. Scope

### Goals

- A FreeDNS-style editor: zones list; records grouped by type; inline edit and delete; type-specific input fields; history with restore.
- A **hidden primary at home**: no inbound ports opened at home; nothing listening on the LAN.
- Publishing to **multiple external secondaries** by standard NOTIFY + AXFR/IXFR. All of them must support TSIG (§3.5). The first is Hetzner.
- **DDNS** for records that point at home, coping with a changing home IP.
- **DNSSEC** (v1.1), signed at home, with DS records entered manually at Namecheap.
- A clear **publishing status** per zone: has every provider got the latest serial?
- **Single user**, behind the proxy's login: a password, or Authentik.

### Non-goals

- URL redirects.
- Multi-user accounts, per-zone permissions, moving zones between users.
- Rivendell acting as a secondary for someone else's primary.
- deSEC. It does not act as a secondary for a customer's primary, and it signs zones itself. It can be revisited if it ever accepts pre-signed zones.
- Reverse zones (nothing prevents adding them later).

---

## 2. Architecture

```
┌──────────────────────────── home LAN ────────────────────────────┐
│                                                                  │
│  browser ──► Caddy, which logs in ──► Rivendell app              │
│                        (the app, BIND and WireGuard share one    │
│                         container network, with its own firewall) │
│                                     │ writes zone files          │
│                                     │ named-checkzone            │
│                                     │ rndc (loopback)            │
│                                     ▼                            │
│                     BIND: hidden primary + inline signer         │
│                     DNS listener: 10.18.7.2:5353 only            │
│                                     │                            │
└─────────────────────────────────────┼────────────────────────────┘
                                      │ WireGuard (started from home)
                                      │ only for what BIND sends and answers
                                      ▼
                remote (public IPv4) — no DNS software
                nftables: provider IPs → :53  ⇒  DNAT to 10.18.7.2:5353
                          home → providers    ⇒  masquerade as the remote
                health check → ntfy if home stops answering
                                      │
                     ┌────────────────┴────────────────┐
                     ▼                                 ▼
              Hetzner DNS secondary              second provider (§3.5)
              primary = remote IP, TSIG          primary = remote IP, TSIG
                     └──────────── NS at registrar ────┘
                                (Namecheap, + DS)
```

The providers believe their primary is the remote. Every packet they send there is passed down the tunnel, and **home BIND answers it**. The remote never parses DNS. If home is off, the providers' requests get no reply, exactly as with a router port-forward to a switched-off server.

### Why this shape

| Decision | Reason |
|---|---|
| Hidden primary + signer at home | One source of truth, with keys that never leave the house. |
| The remote as packet forwarder, not a DNS server | It gives the providers a stable public address and hides the home IP (which may change), without exposing home or holding any state. With signing at home, a relaying BIND on the remote would add nothing. |
| No cache or relay copy on the remote | The secondaries are the cache. They keep serving their full copy until SOA expire. A cache there answering their SOA checks would reset their expire timers and keep them serving indefinitely, even after signatures lapse. |
| Database as source of truth; zone files rendered from it | This gives record IDs, history and restore, templates and validation before anything reaches BIND. It avoids the BIND journal and freeze/thaw that dynamic zones need. |
| IPv4-only transfer path | Providers are configured with the remote's IPv4 address. One address family keeps the forwarding rules and ACLs simple. (The providers still serve the zone over both IPv4 and IPv6.) |

### Data flow for one change

1. User saves a record. The app validates it, bumps the serial, renders the zone file, runs `named-checkzone`, swaps the file into place atomically, stores a snapshot and commits.
2. `rndc reload <zone>`. BIND re-signs the changed data inline and sends NOTIFY to each provider. NOTIFY leaves through the tunnel and is masqueraded as the remote.
3. Each provider queries the remote for the SOA, then IXFR/AXFR. The remote DNATs this to home BIND, which answers with the signed zone.
4. The status checker sees the new serial on every provider nameserver.

---

## 3. Infrastructure

### 3.1 Versions

- **BIND 9.20** (current stable/ESV; 9.18 reached end of life in June 2026).
- BIND shares the WireGuard container's network at home (§3.2), so it sees the providers' real addresses, which its ACLs and NOTIFY need.

### 3.2 WireGuard

The tunnel's addresses are `10.18.7.1` (the remote) and `10.18.7.2` (home). The configurations of both ends are in [`deploy/wireguard`](../deploy/wireguard). Home starts the tunnel, so the remote's has no endpoint for it. At home, only two things go through the tunnel: whatever is sent from `10.18.7.2`, BIND's address, and what is sent to the remote's `10.18.7.1`, which the app asks for home's address (§5.1). `Table = off` and a rule of its own do this. So the tunnel's own packets can't loop back into it, and no provider's address is needed at home ([#65](https://github.com/bfren/rivendell/issues/65)).

Both ends run `wg-quick` in a container, with nothing installed on either host. Keep the remote's `AllowedIPs` for home as narrow as it is here.

Home accepts any source address from the tunnel (`AllowedIPs = 0.0.0.0/0`), because the remote passes on each provider's own. Home BIND therefore sees each provider's real IP, which its rate limit needs. `rp_filter` is loose in that network, because the ordinary route to a provider isn't through the tunnel.

#### Home's network and firewall

The tunnel is a way into home from a public machine. Whoever controls the remote holds its tunnel key and can forge the providers' addresses inside the tunnel. So the rule is: **the only thing the tunnel can reach is BIND on port 5353.**

WireGuard, BIND and the app share one container's network (`network_mode: service:wg`). BIND can then listen on `10.18.7.2`, and the app can use rndc on loopback. No ports are published on the home host, so the tunnel can't reach the host or the LAN, and the LAN can't reach BIND or the app. Only Caddy reaches the app, over a Docker network that holds nothing else (§4.10).

The rules loaded in that network are in [`deploy/primary/rivendell.nft`](../deploy/primary/rivendell.nft).

- **The filter is needed even though nothing else is published**, because the app listens in the same network and the tunnel could otherwise reach it.
- **Load the rules before the tunnel starts**, and stop the container if they fail to load, as on the relay (§3.3).
- **Never use `flush ruleset`**, here or on the relay: it would remove the rules that Docker's own DNS needs in a container.
- **BIND starts last:** after the tunnel is up, and after the app has written `zones.conf`.
- **If the WireGuard container restarts, the other two must too**, because its network is a new one. Compose does this (`restart: true`) when it is Compose that restarts it, but Docker's own `docker restart` or restart policy doesn't. A reboot of the host is fine ([#36](https://github.com/bfren/rivendell/issues/36)).
- **It uses a smaller build of the relay's image**, without the checks. `bfren/wireguard` isn't used at either end: it is a server that writes its own configuration, and it has no nftables ([#36](https://github.com/bfren/rivendell/issues/36)).

### 3.3 The remote (forwarder only)

The relay is one container, so the remote needs only Docker and a kernel with WireGuard built in (Linux ≥ 5.6). The tunnel interface, the nftables table and the health check all live in the **container's own network**. Running it directly on the host was dropped: the host's other services and Docker's own rules would need a wider and more fragile rule set ([#34](https://github.com/bfren/rivendell/issues/34)).

The files are in [`deploy/relay`](../deploy/relay): the rules are in [`rivendell.nft`](../deploy/relay/relay/etc/rivendell/rivendell.nft).

- The table is `inet`, so its drop policies cover IPv6 as well. Nothing here uses IPv6.
- The **masquerade** applies only to traffic home *starts*, which is NOTIFY. It makes NOTIFY come from the remote's IP, which is the address the providers transfer from. Replies to forwarded requests are un-NATed by conntrack automatically. The app's status checks (§4.8) don't use the tunnel, so the providers and the registry see home's own address. Only the zone's data has to come from the remote ([#65](https://github.com/bfren/rivendell/issues/65)).
- The **UDP limit** is there because a UDP source address can be forged, so anyone could send queries "from" a provider, and home would send the larger answers to it. TCP isn't limited, because its handshake proves the address. A flood can use up the allowance and delay the providers' SOA checks, but transfers use TCP. Home BIND limits its answers too (§3.4). The numbers are starting points.
- **The cloud provider's firewall:** allow UDP 51820 and TCP/UDP 53 from anywhere, and SSH as now. The relay drops queries from any address that isn't in `SECONDARIES`. Behind NAT, as in Azure, forward the three ports to the machine's private address, which is what `RELAY_IP` must be. Allow nothing to the relay's ports over IPv6.
- Inbound: provider → remote:53 → Docker publishes it into the container → container nftables DNAT → WireGuard → home. With Docker's iptables publishing, external source IPs are preserved, so filtering on `@secondaries` still works inside the container (verify, §12).
- Outbound NOTIFY: home → WireGuard → container masquerade → Docker masquerade → leaves from the remote's IP.
- **Start-up** happens in this order, and the container stops if any step fails, so it never forwards packets without its rules:
  1. Check that the ntfy settings are there, that every entry in `SECONDARIES`, and `HOME_TUNNEL_IP`, is an IPv4 address, that there is at least one secondary, and that `HOME_PORT` is a port.
  2. Write them to a file that the rules include, and load the rules.
  3. Bring up the tunnel.
- **No `read_only: true`:** the `bfren/alpine-s6` base image sets up files under `/etc/bf` when it starts, and fails if it can't ([#34](https://github.com/bfren/rivendell/issues/34)).
- **Health check:** every 5 minutes the relay asks home's BIND for its version. It sends an ntfy alert after 3 failures in a row, and again on recovery. This is the only way you'll hear about a home outage, because the app itself is at home.
  - BIND answers this whatever zones it has, so the check needs no setting and gives no false alarm before the first zone is added ([#65](https://github.com/bfren/rivendell/issues/65)). It shows that BIND answers, and not that the zones are loaded, which the app checks (§4.8).
  - The test is that `dig` succeeds *and* prints something. Both parts are needed: `dig` exits 0 when BIND refuses to answer, and prints nothing. When home is down it exits 9, but prints the error on stdout, so looking only for output would report a dead home as healthy.
  - An alert that can't be sent is tried again at the next check.
- **The check is a loop and not a cron job:** with only `NET_ADMIN`, the base image's cron runs no jobs, and doesn't say so ([#36](https://github.com/bfren/rivendell/issues/36)).
- **ntfy:** alerts are sent with an access token (`Authorization: Bearer …`), read from `.env`. The topic must refuse anonymous reading and writing. Otherwise anyone who learns its address could read the alerts, or send a false "recovered".

**`SECONDARIES` is the only list of the providers' addresses.** It used to be in home's `AllowedIPs` and BIND's ACLs as well, and the copies were hard to keep the same. Without them, someone who controls the remote could ask home for single records, which are public, but still couldn't copy a zone without its key ([#65](https://github.com/bfren/rivendell/issues/65)).

### 3.4 Home BIND (primary + signer)

The configuration is [`deploy/primary/named.conf`](../deploy/primary/named.conf).

Rendered `zones.conf`, with the keys first and then one block per zone:

```
key "example.com.198.51.100.1" { algorithm hmac-sha256; secret "…"; };
key "0f8fad5b-….example.com" { algorithm hmac-sha256; secret "…"; };

zone "example.com" {
    type primary;
    file "/var/lib/rivendell/bind/zones/example.com.db";
    inline-signing yes;                         // always on; harmless while unsigned
    dnssec-policy none;                         // "rivendell" when DNSSEC is enabled (§6)
    allow-transfer { key "example.com.198.51.100.1"; key "0f8fad5b-….example.com"; };
    also-notify {
        213.239.242.238 key "example.com.198.51.100.1";
        213.133.100.103 key "example.com.198.51.100.1";
        193.47.99.3     key "example.com.198.51.100.1";
        216.218.130.2   key "0f8fad5b-….example.com";
    };
};
```

Notes:

- **Port clash:** none. BIND listens only in its own container network, so Pi-hole on port 53 doesn't matter, whatever host this runs on.
- **Transfer access** is by TSIG key only (§3.5). A provider without one can't copy the zone, and the transfer addresses are never rendered ([#41](https://github.com/bfren/rivendell/issues/41)).
- **The zones' keys are in `zones.conf`**, beside the zones that use them, so one `rndc reconfig` loads both, and a key can't be missing when its zone needs it. BIND refuses the whole configuration for a missing key, and `named-checkconf` doesn't notice one. The file can be read only by the app and BIND. `named.conf` includes only `rndc.key` ([#69](https://github.com/bfren/rivendell/issues/69)).
- **App/BIND split.** The app owns the unsigned zone file and BIND only reads it ([#28](https://github.com/bfren/rivendell/issues/28)).
  - For a signed zone, BIND writes its signed copy and journals (`*.signed`, `*.jnl`, `*.jbk`) beside it. If it can't, it never signs the zone, but keeps serving it and only logs an error. For a zone with `dnssec-policy none` it writes nothing there.
  - So the app creates `zones/` writable by its group, `www` (GID 1000), and BIND's user must be in that group, as it is in the `bfren/bind` image (§11). A `zones/` folder that is already there keeps its mode: run `chmod g+w` on it once.
  - BIND can write only in `zones/` and `log/`, so it can't replace `zones.conf`, and the app can delete BIND's files because it owns the folder. Running BIND as the app's own user would be simpler, but would let it change all the app's files.
- **Why a provider was refused** is only in BIND's log, so `named.conf` also writes transfers and refusals to `log/transfers.log` in the shared folder, and the app reads it each time a zone's page or its settings open. BIND doesn't start if the folder is missing, so the app makes it at start-up, before BIND, which waits for the app. Everything still goes to the container's log too, which `./rv check` reads ([#76](https://github.com/bfren/rivendell/issues/76)).
- **Shared folder.** The app and BIND share `/var/lib/rivendell/bind`. Both must see it at the same path, because `zones.conf` holds full paths. It belongs to `www` in the image. If it is mounted from the host, its owner must be set there: the app doesn't change it at start-up, because that would take BIND's own files too.
- **Shared tooling.** The app image has BIND's tools but never runs `named`. The app's `rndc` uses the key in `/etc/bind/rndc.key`, which must be mounted there and readable by the app's user, `www` (UID 1000): the image has none.
- **The app never needs a DNS listener.** It controls BIND over rndc on loopback. It reads the served (signed) serial with a local SOA query to `10.18.7.2:5353`.
- **Local resolution.** Because inline signing serves the *signed* zone, an Unbound stub to home BIND would validate correctly. It isn't needed, though, and the LAN can't reach home BIND (§3.2): LAN clients resolve through the public path.

### 3.5 External secondaries

**Every provider must support TSIG on transfers.** Without a key, the only check is the sender's address, and whoever controls the remote can forge that in both directions:

- They could copy a zone from home.
- They could send the provider a **false zone**, and so change any record, including the CAA and ACME records that protect certificates (§5.3). For an unsigned zone, nothing would show it.

**A key belongs to one zone, for one provider.** A provider never has a key, and zones never share one. The app makes it when the provider is ticked for the zone. Hetzner and Hurricane Electric both want a different name for each zone, and a secret that leaks then affects one zone at one provider. Removing the provider or the zone deletes the key at once. The app knows both providers' details (`KnownProviders`), and asks for them only for another one ([#69](https://github.com/bfren/rivendell/issues/69)).

With a key, the remote can only delay or drop traffic. DNSSEC would also expose a false zone, but it comes later (v1.1), and it doesn't protect transfers.

| | Hetzner DNS (Hetzner Console) |
|---|---|
| Set-up | Create a *secondary* zone. Primary = the remote's IPv4 address, port 53. TSIG hmac-sha256. Hetzner names the key itself, `<zone>.<remote IPv4>`, and home must use that name. The app reads the address from `Rivendell__PrimaryAddress`. *Seen with a real zone on 22 December 2026* ([#65](https://github.com/bfren/rivendell/issues/65)). Scriptable via Cloud API (`mode: secondary`). |
| Pulls from | The addresses of its nameservers: 213.239.242.238, 213.133.100.103 and 193.47.99.3. *Seen with a real zone on 22 December 2026* ([#69](https://github.com/bfren/rivendell/issues/69)). |
| Auth | TSIG + source IP (the remote's firewall) |
| NS names to publish | ns1.first-ns.de, robotns2.second-ns.de, robotns3.second-ns.com ([docs](https://docs.hetzner.com/networking/dns/overview/), and with a real zone on 22 December 2026) |
| Constraint | The zone's NS records must include Hetzner's nameservers. |
| Pre-signed DNSSEC | Unverified: test before v1.1 (§12) |

The **second provider** isn't chosen yet (§11). It must also serve pre-signed DNSSEC zones, or it would have to be replaced in v1.1. The app knows Hurricane Electric's details, which worked with a real zone on 22 December 2026 ([#69](https://github.com/bfren/rivendell/issues/69)). What is known about each:

| | TSIG | For | Against |
|---|---|---|---|
| [Hurricane Electric](https://dns.he.net) | Yes, [since 2019](https://www.ctrl.blog/entry/he-2nd-dns-tsig) (hmac-sha256 works; it refused the key name `he-xfr`, and took `<random ID>.<zone>`) | Free. Large anycast network. | Refuses a zone until its nameservers are listed at the registrar, so they can't answer for a while. A domain in use needs another provider first ([#112](https://github.com/bfren/rivendell/issues/112)). Was said in 2019 to ignore NOTIFY for a zone that changes every hour or more often, which would slow DDNS. |
| [LEDNS](https://ledns.eu/secondary/) | Yes, hmac-sha256, one key per zone | Free. European. | Up to 5 zones. Two nameservers, IPv4 only as listed. Run by one person, with no warranty. Doesn't mention pre-signed zones. |
| 1984 FreeDNS | Not mentioned in its product page or FAQ | Free. Has a "failover master", which keeps a zone alive beyond SOA expire. | Can't be used unless it supports TSIG. |

### 3.6 Registrar (Namecheap)

- Nameservers: **Custom DNS** = the union of the providers' NS names for the zone.
- DNSSEC: Domain → Advanced DNS → DNSSEC (shown for Custom DNS). Enter Key Tag, Algorithm (13), Digest Type (2) and Digest, all of which Rivendell displays (§6).
- Namecheap lists TLDs where it can't manage DNSSEC. Check each domain.

---

## 4. Application

### 4.1 Stack

| Area | Choice |
|---|---|
| Runtime | .NET 11, **Native AOT from day one** (`PublishAot=true`, warnings treated as errors) |
| Host | **Merlin** (currently `1.0.0-rc.4`), on ASP.NET Core's Kestrel |
| HTML templates | Merlin's `.plume` files, compiled to C#. Templates are logic-free. |
| Interactivity | htmx 4, vendored and pinned (no CDN) |
| CSS (v1) | Tabler (MIT), with its script, vendored and pinned. **Sassy in v2.** |
| Icons | Bootstrap Icons, vendored SVG sprite |
| Fonts | Inter for text and Outfit for headings, vendored and pinned. Inter's alternative letters are used throughout: they tell I from l and O from 0, so record data needs no monospaced font ([#53](https://github.com/bfren/rivendell/issues/53)) |
| Style | Functional core, imperative shell; Wrap `Result`/`Maybe` throughout. Needs **Wrap 3.0** (currently `3.0.0-rc.4`, which Merlin needs): 2.0.0 fails the AOT publish with a trim warning (IL2090 in `F.Format`). |
| Storage | SQLite (WAL) via **Microsoft.Data.Sqlite with hand-written mapping functions** (no Dapper: its AOT generator's status on current .NET is unclear, and so few tables don't need it) |
| DI | None: `Composition` builds the few objects the host needs by hand. Pure.DI was dropped, because it put its whole API, with 250 broken doc links, into our assembly for very little wiring. DryIoc was tried, and gives trim and AOT warnings ([#20](https://github.com/bfren/rivendell/issues/20)) |
| DNS status checks | `dig` as a process (alongside `named-checkzone`, `named-compilezone` and `rndc`) |
| Auth | Caddy asks for a password, or uses forward-auth to Authentik; app trusts identity headers only from the proxy. `Hook.Csrf()` refuses changes sent by other sites (§4.10) |
| Container | Multi-stage build that compiles the AOT binary **on Alpine** (linux-musl-x64 / linux-musl-arm64). It runs on `bfren/alpine-s6`, as an S6 service and as `www`, like the other bfren images. Not `bfren/aspnet`, which would add a .NET runtime that the binary doesn't use. This made the image bigger: 46 MB compressed instead of 38 MB on arm64 ([#22](https://github.com/bfren/rivendell/issues/22)). That is without the app's debug symbols, which would add another 12 MB, and which only a native crash dump needs ([#29](https://github.com/bfren/rivendell/issues/29)) |
| Local development | A normal build from the host, run in `bfren/aspnet` with BIND's tools (`Dockerfile.dev`, `scripts/run.ps1`), because the AOT build is too slow to repeat after every change ([#21](https://github.com/bfren/rivendell/issues/21)) |
| Tests | xUnit v3 on Microsoft.Testing.Platform (opted into in `global.json`; the .NET 11 SDK no longer runs these tests through VSTest) + NSubstitute + the Wrap test-support package; the domain layer needs no mocks |
| Front-end build | None beyond vendored files (dart-sass arrives with Sassy in v2) |

### 4.2 Solution layout

```
rivendell/
├─ docs/design.md
├─ src/
│  ├─ Rivendell.Domain/     pure: types, parsing, validation, rendering, serials, NS + config generation
│  ├─ Rivendell.Bind/       effects: zone file IO, named-checkzone, rndc, dig, asking the relay
│  ├─ Rivendell.Data/       effects: SQLite (Microsoft.Data.Sqlite), migrations, mapping functions
│  ├─ Rivendell.App/        use cases: host-agnostic handlers, view models, background loops
│  └─ Rivendell.Web/        Merlin adapter only: route table, form reading, Result → Reply, templates, hosting
├─ tests/
│  ├─ Tests.Rivendell.Domain/   round-trip, validation and golden-file tests (no IO)
│  ├─ Tests.Rivendell.Data/     migrations, zones, providers and snapshots, on real SQLite files
│  ├─ Tests.Rivendell.App/      handlers with substituted effects
│  ├─ Tests.Rivendell.Web/      the real app over HTTP, and turning a Result into a reply
│  └─ Tests.Rivendell.Bind/     file handling, and the rendered files against real BIND in a container (needs Docker)
├─ overlay/        what the app's image adds to bfren/alpine-s6: its service and health check
├─ scripts/        run.ps1, aot-check.ps1 and deploy-check.ps1
└─ deploy/
   ├─ primary/     docker-compose.yml, .env.example, named.conf, nftables rules
   ├─ proxy/       what to add to bfren/caddy-proxy to use Authentik, and to a Caddyfile for either login
   ├─ setup/       the image that makes and checks the files on each machine, and the helper, rv
   ├─ relay/       Dockerfile for both ends of the tunnel, docker-compose.yml, .env.example, nftables rules, health check
   └─ wireguard/   *.conf.example
```

`Rivendell.Domain` has no IO and no clock. Time, the current serial and so on are passed in. `Rivendell.App` references no ASP.NET types. Only `Rivendell.Web` refers to Merlin (§4.11).

Shared files (EditorConfig, build settings, workspace, GitHub workflows) follow the other bfren .NET repositories. Rivendell has no `Pack.csproj`, because it ships as Docker images and not as NuGet packages. Publishing a release builds the four images (`rivendell`, `rivendell-relay`, `rivendell-setup` and `rivendell-tunnel`) with bfren/dotnet's shared `docker.yml`, and the compose files in `deploy/` use them, pinned to the version ([#61](https://github.com/bfren/rivendell/issues/61)).

On each machine, `.env` says which of the two it is, and which versions it runs. Both halves of the helper read it there: when each guessed from the files, they could disagree, and `./rv check` reported faults that weren't there. An upgrade changes the versions in `.env` and replaces `docker-compose.yml`, so nobody's own changes go in that file ([#88](https://github.com/bfren/rivendell/issues/88)).

The remote is upgraded first, because only home can start the tunnel, and it does so when it starts. The relay serves its version to home at `http://10.18.7.1:8080/version`, and `./rv upgrade` at home stops if that is older than the new one. If there is no answer it goes on, because the tunnel can be down just after the remote's upgrade ([#116](https://github.com/bfren/rivendell/issues/116)).

GitHub runs `scripts/deploy-check.ps1` on a pull request that changes the deploy files, and on `main` when `src/` changes too, so that most pull requests don't wait for it ([#74](https://github.com/bfren/rivendell/issues/74)). It keeps the app's image between runs, and builds it only if something that goes into it has changed ([#92](https://github.com/bfren/rivendell/issues/92)). On `main` it skips the check if a pull request's has passed on exactly the same files ([#106](https://github.com/bfren/rivendell/issues/106)).

### 4.3 Data model (SQLite)

```sql
CREATE TABLE zone (
    id            INTEGER PRIMARY KEY AUTOINCREMENT, -- never reused
    name          TEXT    NOT NULL UNIQUE,          -- 'example.com.' (lower-case, with the trailing dot)
    serial        INTEGER NOT NULL,                 -- YYYYMMDDnn (unsigned serial)
    default_ttl   INTEGER NOT NULL,                 -- 3600 for a new zone
    soa_rname     TEXT    NOT NULL,                 -- 'hostmaster.example.com.'
    soa_refresh   INTEGER NOT NULL,                 -- 3600 for a new zone
    soa_retry     INTEGER NOT NULL,                 -- 600
    soa_expire    INTEGER NOT NULL,                 -- 2419200, 4 weeks (§6.1)
    soa_minimum   INTEGER NOT NULL,                 -- 300, the negative-caching TTL
    dnssec        TEXT    NOT NULL,                 -- off | signing | awaiting-ds | secure | unsigning
    created_at    TEXT    NOT NULL,
    updated_at    TEXT    NOT NULL
);

CREATE TABLE record (
    id        INTEGER PRIMARY KEY AUTOINCREMENT,  -- never reused
    zone_id   INTEGER NOT NULL REFERENCES zone(id) ON DELETE CASCADE,
    name      TEXT    NOT NULL,   -- relative owner: '@', 'www', '_sip._tcp', '*.dev'
    type      TEXT    NOT NULL,   -- 'A', 'MX', ...
    ttl       INTEGER NOT NULL,
    rdata     TEXT    NOT NULL,   -- canonical presentation format; names absolute with trailing dot
    ddns      TEXT    NULL,       -- NULL | 'home'   (A/AAAA only)
    comment   TEXT    NULL,       -- a note for people, never published
    UNIQUE (zone_id, name, type, rdata)
);

CREATE TABLE provider (               -- an external secondary service
    id            INTEGER PRIMARY KEY,
    kind          TEXT NOT NULL,        -- hetzner | hurricane | other: decides the form of its keys' names
    name          TEXT NOT NULL UNIQUE, -- such as 'Hetzner'
    ns_names      TEXT NOT NULL,        -- JSON array of FQDNs (published as NS)
    ns_addresses  TEXT NOT NULL,        -- JSON array (status checks)
    transfer_ips  TEXT NOT NULL,        -- JSON array (for SECONDARIES on the remote; never in zones.conf)
    notify_ips    TEXT NOT NULL         -- JSON array (also-notify)
);

CREATE TABLE zone_provider (
    zone_id     INTEGER NOT NULL REFERENCES zone(id) ON DELETE CASCADE,
    provider_id INTEGER NOT NULL REFERENCES provider(id),
    position    INTEGER NOT NULL,   -- the first provider's first nameserver is the MNAME
    tsig_key    TEXT    NOT NULL,   -- the name of this zone's key at this provider
    tsig_secret TEXT    NULL,       -- NULL only for a key from before #69 whose file hasn't been found
    PRIMARY KEY (zone_id, provider_id),
    UNIQUE (zone_id, position)
);

CREATE TABLE snapshot (               -- history; one row per successful publish
    id           INTEGER PRIMARY KEY,
    zone_id      INTEGER NOT NULL REFERENCES zone(id) ON DELETE CASCADE,
    serial       INTEGER NOT NULL,
    created_at   TEXT    NOT NULL,
    reason       TEXT    NOT NULL,    -- 'edit', 'ddns', 'restore', 'import', 'provider'
    records_json TEXT    NOT NULL,    -- for restore
    zone_text    TEXT    NOT NULL     -- for viewing / diffing
);

CREATE TABLE pending_reload (         -- zones with a saved change that BIND has not been told about (§4.5)
    zone_name TEXT NOT NULL PRIMARY KEY   -- a name, not a foreign key: the zone may have been removed
);

CREATE TABLE setting (key TEXT NOT NULL PRIMARY KEY, value TEXT NOT NULL);
-- 'home.ipv4' and 'home.ip.checked_at': the last address seen, and when (§5.1)

-- Later (dyndns2 endpoint)
CREATE TABLE ddns_token (
    id           INTEGER PRIMARY KEY,
    record_id    INTEGER NOT NULL REFERENCES record(id) DEFERRABLE INITIALLY DEFERRED, -- see below
    token_hash   TEXT    NOT NULL,    -- store a hash, never the token
    created_at   TEXT    NOT NULL,
    last_used_at TEXT    NULL
);
```

- **Every table is `STRICT`**, so SQLite refuses a value of the wrong type.
- **Migrations** run at start-up, before the app takes requests. Each is a file in `src/Rivendell.Data/Migrations/`, listed in `Migrations.All`, and runs once in its own transaction. SQLite's `PRAGMA user_version` holds the number of the last one. SimpleMigrations was tried and dropped: it finds migrations by reflection, so it crashes under Native AOT ([#10](https://github.com/bfren/rivendell/issues/10)). There are no down migrations: to go back, restore a backup of the database.
- **Saving a zone deletes its records and inserts them again**, keeping their IDs. Updating them one at a time would break the unique constraint when two records swap values. So the foreign key of `ddns_token` must be deferred, not cascade: cascading would delete the tokens on every save. A record's tokens must then be deleted before the record is.
- **IDs of deleted zones and records are never used again**, so an old browser tab can't edit the wrong one.

**The TSIG secrets are in the database**, because the app makes them, and one transaction then covers the zone and its key. This reverses an earlier rule that they lived only in key files, which would have needed the app to keep files and rows in step. The database file can be read only by the app's user (mode 0600), and its backups must be kept safe. The history doesn't hold them. The rndc, WireGuard and DNSSEC keys are never in the database, and no secret is ever in git ([#69](https://github.com/bfren/rivendell/issues/69)).

**Keys made before that** are in files in `v/keys`. The migration moves each key's name to its zones, and at start-up the app reads the secret of any that has none, so nothing changes at the providers.

### 4.4 Domain types (sketch)

```csharp
// Owner names are relative to the zone; targets are always absolute.
// Both can only be created by parsing, so every instance is valid.
public sealed record DomainName;                         // lower-case, trailing dot
public sealed record OwnerName;                          // '@', 'www', '*.dev', '_sip._tcp'

public closed record RData;
public sealed record A(IPAddress Address) : RData;
public sealed record Aaaa(IPAddress Address) : RData;
public sealed record Cname(DomainName Target) : RData;
public sealed record Mx(ushort Preference, DomainName Exchange) : RData;   // "." allowed (null MX)
public sealed record Txt(string Text) : RData;                            // logical value; chunked on render
public sealed record Srv(ushort Priority, ushort Weight, ushort Port, DomainName Target) : RData;
public sealed record Caa(byte Flags, string Tag, string Value) : RData;
public sealed record Ns(DomainName Host) : RData;          // delegations below the apex only
public sealed record Raw(string Type, string Text) : RData; // TLSA, SSHFP, HTTPS… validated by named-checkzone only

// An unsaved record has its own negative Id, so a Problem can be traced to it.
public sealed record Record(long Id, OwnerName Name, uint Ttl, RData Data, Maybe<string> Ddns, Maybe<string> Comment);
public sealed record Zone(long Id, DomainName Name, uint Serial, uint DefaultTtl, Soa Soa, DnssecState Dnssec,
                          ImmutableArray<ZoneProvider> Providers, ImmutableArray<Record> Records);
public sealed record ZoneProvider(Provider Provider, TsigKey Key);          // a key for each zone at each provider (§3.5)
public sealed record TsigKey(string Name, Maybe<string> Secret);

// Not a Result, which carries a single Failure: the editor needs every problem at once, plus the warnings.
public sealed record Validation(ImmutableArray<Problem> Errors, ImmutableArray<Problem> Warnings);
public sealed record Problem(Maybe<long> RecordId, string Field, string Message);   // no RecordId: about the whole zone

// Pure functions (all in Rivendell.Domain):
Result<RData>  RDataText.Parse(string type, string text);
string         RDataText.Render(RData data);                // Parse ∘ Render = id (tested)
Validation     ZoneRules.Validate(Zone zone);               // rules in §4.6, every problem collected
ImmutableArray<Problem> ZoneRules.ValidateProvider(Provider provider); // the same rules, before a zone uses it
uint           Serial.Next(uint current, DateOnly today);
string         ZoneFile.Render(Zone zone);                  // §4.7
string         ZonesConf.Render(IEnumerable<Zone> zones, BindPaths paths);
Result<string> TsigKey.NameFor(ProviderKind kind, DomainName zone, Maybe<IPAddress> primary, Guid id);
```

`Ns` and `Raw` are in the domain from v1, although the v1 editor can't add or edit them (§10). Without them, importing a zone that holds a delegation, TLSA or SSHFP record would fail or lose that record ([#4](https://github.com/bfren/rivendell/issues/4)).

### 4.5 Publish pipeline

All writes, whether from UI edits, DDNS, restores or imports, go through **one** publisher. It is a background service reading a `Channel<PublishRequest>`, so publishes for the same zone are serialised. Several DDNS triggers that arrive together collapse into one publish.

```
Publish(zoneId, change):
  1. BEGIN transaction
  2. Load zone + records; apply change in memory                 → Result<Zone>
     Make a key for each provider that is new to the zone
  3. Validate                                                     (pure; any errors → one Failure, problems back to UI)
  4. serial = Serial.Next(zone.Serial, today)
  5. text   = ZoneFile.Render(zone with serial)                   (pure)
  6. Save change + serial + snapshot + "pending reload"           (not committed yet)
  7. Write text to zones/<zone>.db.tmp; named-checkzone it        (fail → rollback; show checker output)
     Copy current → .prev; rename .tmp → current                  (there is always a file for BIND to read)
     If zones.conf changes too: the same, with named-checkconf    (fail → rollback; restore the zone's .prev)
  8. COMMIT                                                       (fail → restore each .prev)
     Delete each .prev, which can hold a key that was removed
  9. rndc reconfig, if zones.conf changed; rndc reload <zone>     (fail → still "pending reload"; retried)
     Clear "pending reload"
 10. Trigger status check
```

Using Wrap, steps 2–9 form one railway: each step returns a `Result`, and the first failure stops the chain and carries a typed error back to the UI. Saving comes before the files, so once they are in place only the commit can fail.

**Sync** runs at start-up and every minute, on the same background service. It rewrites any file that doesn't match the database, such as after a crash between steps 7 and 8, then tells BIND about every zone that is pending. "Pending reload" is saved with the change itself, so a crash or restart before step 9 can't lose it ([#11](https://github.com/bfren/rivendell/issues/11)).

**`rndc reload` only queues the work**, so it succeeds even if BIND then refuses the file. Step 7 makes that unlikely, and the "Loaded" status check (§4.8) is what confirms it.

**`zones.conf` can't be checked alone**, because the DNSSEC policy it names is defined in `named.conf`. The app checks it through a temporary file that defines the policy and includes it.

**Zone-level changes** (add or remove a zone, change which providers serve it, toggle DNSSEC policy) go through the same steps, and change `zones.conf`. A removed zone's files are deleted once BIND has dropped it. A zone must be removed only after its delegation has gone from the registrar. The form warns about this and asks for a tick, but doesn't check the registrar (§4.9).

**The editor shows each problem beside its field.** The single `Failure` from step 3 holds the list of problems in its arguments, so it still says which record and field each one is about ([#16](https://github.com/bfren/rivendell/issues/16)).

**Adding a provider** also goes through the publisher, but publishes nothing, because no zone uses it yet. A zone's providers are read again when its change is made, so an old copy is never published.

**Changing a provider's own details** (its nameservers or addresses) publishes every zone that uses it, because those details are in the zone files and `zones.conf`. It is one change: one transaction saves the provider and takes every zone through steps 3–7, saving them all before the first file is touched, and `zones.conf` is written once. If any zone fails, nothing is saved and every file is put back. In step 9, a zone that can't be reloaded stays pending and the others are still reloaded ([#13](https://github.com/bfren/rivendell/issues/13)).

### 4.6 Validation rules

Errors block publishing. Warnings are shown but allowed. `Validate` returns both lists, each problem naming its record and field (§4.4), and the publish pipeline turns any errors into a single `Failure` ([#5](https://github.com/bfren/rivendell/issues/5)).

- **Owner names:** the UI accepts `www`, `www.example.com` or `www.example.com.`, and an empty name for the zone itself. Labels of 1–63 octets; the whole name at most 253; letters, digits and hyphen, plus `_` for service labels; `*` only as the whole leftmost label.
- **Host names:** the owners of A, AAAA and MX records, the targets of MX, SRV and NS, the providers' nameservers and the domain of the SOA contact can't have underscores, or a hyphen at either end of a label. BIND refuses to load the whole zone otherwise.
- **Targets:** stored absolute. The UI accepts `host`, `host.example.com` or `host.example.com.` and normalises, which prevents the classic missing-dot bug. A name with no dot is relative to the zone; a name with a dot is already complete, so `a.b` in `example.com` is `a.b.`, not `a.b.example.com.`.
- **TSIG key:** its name is made of the same characters as a domain name, because it is written into `zones.conf`. It can't be `rndc-key`, which controls BIND, and two different keys can't have one name.
- **CNAME:** not at the apex; nothing else may exist at the same name; at most one CNAME per name.
- **Apex NS:** generated from providers and never user-editable. User NS records are allowed only *below* the apex (delegations). Warn when a delegation needs glue and has none.
- **MX/SRV/NS targets:** must be names, not IP literals. Warn if the target is a CNAME inside this zone (RFC 2181 §10.3). Null MX `0 .` is allowed (RFC 7505).
- **RRset TTL consistency:** every record in an RRset (same name and type) shares one TTL (RFC 2181 §5.2). A record whose TTL differs is refused, and the form then offers to change the whole set.
- **Duplicates:** an identical name/type/rdata is rejected.
- **DDNS:** an A record that uses it must be the only A record at its name. Another could hold home's address, now or later, and the zone would then be refused at every update as having duplicates. So one name can't point at both home and another server ([#37](https://github.com/bfren/rivendell/issues/37)).
- **TXT:** any length. It is split into ≤255-octet strings on render, with `"` and `\` escaped. Several strings are joined into one when parsed, as SPF and DKIM need. That changes a record that uses them as separate values, such as DNS-SD's `"a=1" "b=2"`, so the import preview warns about any record with several strings that total 255 octets or less ([#7](https://github.com/bfren/rivendell/pull/7)).
- **CAA:** flags 0 or 128; tags `issue`, `issuewild` and `iodef` get guided fields; others go through `Raw`.
- **TTL:** one of 60, 120, 300, 900, 1800, 3600, 10800, 21600 or 86400 (the choices 1984 offers, plus 60). Any other value is an error. Ticking DDNS on a record suggests 300, unless another was chosen first or it is shorter already. Import rounds other values down to the nearest of these (or up to 60) and shows the change in the preview.
- **Data:** must be the same after being rendered and parsed again, so nothing typed into a record can change another line of the zone file.
- **Generated types:** SOA and the records BIND adds when signing (DNSKEY, RRSIG, NSEC, NSEC3, NSEC3PARAM, CDS, CDNSKEY) are refused, and import drops them with a note, along with `TYPE65534`, where BIND keeps track of signing. A key left over from an old host would otherwise be served beside BIND's own.
- **SOA timers:** refresh and retry at least 5 minutes each; negative-cache TTL from 1 minute to 1 day; expire longer than refresh and retry together, and at most 30 days, when signatures are renewed (§6.1).
- **Zone name:** not the root, `.`.
- **Final gate:** `named-checkzone -k fail -i local` on the rendered file. Without `-k fail` it only warns about a bad host name that `named` then refuses to load. `-i local` limits the integrity checks to names inside the zone, so it never needs network access.

### 4.7 Zone rendering

```
$ORIGIN example.com.
$TTL 3600
@ IN SOA <first provider NS>. hostmaster.example.com. (
    2026121901 ; serial
    3600 ; refresh
    600 ; retry
    2419200 ; expire
    300 ) ; negative-cache TTL
@ 86400 IN NS ns1.first-ns.de.
...
www 3600 IN A 192.0.2.1
...
```

- **NS** records are generated from `zone_provider`, never the hidden primary. The other records follow, sorted by owner, then type, then rdata, so diffs show only real changes.
- **Serial:** `Serial.Next = max(today × 100, current + 1)`. More than 99 changes in a day simply runs into the next day's range, which is harmless. With inline signing, the *served* (signed) serial may run ahead of this as BIND re-signs. Status checks therefore compare providers with the served serial (§4.8).
- **MNAME** is the first provider nameserver, not the hidden primary, so nothing leaks and checkers that expect MNAME ∈ NS are satisfied.
- Output is deterministic. The same zone always renders byte-identically, so snapshots diff cleanly and there's a golden-file test per record type.

### 4.8 Status checks

A background service checks every zone every 60 s, and 10 s after a publish. BIND waits 5 s before it notifies the providers, which then need time to copy the zone, so a check made at once would always find them out of date ([#27](https://github.com/bfren/rivendell/issues/27)). What it finds is kept in memory, not in the database.

| Check | How | Healthy when |
|---|---|---|
| Loaded (not built yet) | `rndc zonestatus <zone>` | loaded (unsigned) serial = DB serial |
| Served | SOA query to `10.18.7.2:5353` | served serial known (the reference for providers) |
| Each provider NS | SOA query to each NS address. IPv4 only as deployed, because the app's container has no IPv6 (§3.2) | serial = served serial |
| Registrar | NS at the parent, asking the parent's own servers | matches the zone's generated NS set |
| DNSSEC (v1.1), if on | DNSKEY at home; DS via resolver; RRSIG expiry | DS matches the key; signatures valid > 7 days |

The UI shows per-zone pills, such as `Home ✓ · Hetzner 3/3 ✓ · Hurricane Electric 5/5 ✓ · Registrar ✓`. DNSSEC's comes in v1.1. The zone's page has the details. Each mark is one of:

- **✓** it matches.
- **✗** it differs. For the registrar this is normal partway through a migration (§9), so the page says which nameservers to add and remove, and doesn't call it a fault.
- **?** it couldn't be checked, or hasn't been since the last change.

How the checks work:

- **Home** is ✓ when the served serial is the one in the database, or later. This stands in for the "Loaded" check, which isn't built yet. Without it, a change that BIND refused would look fine, because every provider would match the old serial.
- **A provider that answers without the zone** is ✗, and one that doesn't answer is ?. A provider with no nameserver addresses is ?.
- **The registrar's nameservers** are the ones the parent zone lists. A resolver is used only to find the parent's servers. It can't be asked for the list itself, because it can return the zone's own NS records, which would match even when the registrar is out of date. For the same reason, a parent server that also serves the zone, and so answers from it, gives ?.
- **Home BIND's address** is the setting `Rivendell__HomeServer`.

In v1.2, an **ntfy** alert will be sent if any provider is stale for more than an hour, a reload is pending, or signatures have less than 7 days left. (Alerts about home itself being down come from the remote, §3.3.)

### 4.9 Screens

- **Zones:** name, serial, status pills, DNSSEC badge (v1.1); add zone; import. With no zones, it shows what to do next instead of an empty table: add a provider if there are none, because every zone needs one, or else import or add a zone ([#56](https://github.com/bfren/rivendell/issues/56)). The providers page does the same.
- **Zone:** modelled on the FreeDNS page:
  - Options bar: *AXFR* (the zone file), *Check* (named-checkzone output), *History* (snapshot list → view, restore; diff in v1.2), *Settings* (below), *Remove*.
  - New record form with fields that change by type (MX/SRV priority; SRV weight, port and target; CAA flags, tag and value; and so on).
  - Records grouped by type with inline edit/delete via htmx, and a DDNS toggle on A.
  - Status card: what the last check found about home, each provider address and the registrar (§4.8). It closes to its header, with a tick, when every row is green ([#73](https://github.com/bfren/rivendell/issues/73)). The NS rows have no marks of their own, because a provider's names and addresses are separate lists.
  - NS rows read-only, and last, so that the records that can be edited come first ([#112](https://github.com/bfren/rivendell/issues/112)).
  - A line for each provider that needs setting up, was refused, isn't fully listed at the registrar or couldn't be checked, with a link to the settings, which have the steps. It says which, because one that couldn't be checked may have been set up long ago ([#94](https://github.com/bfren/rivendell/issues/94)).
  - DNSSEC card (v1.1): state, DS values with copy buttons, and parent check.
- **Zone settings:** the SOA and default TTL, and a tick for each provider that serves the zone. The steps are here and not on the zone's page, because they are rarely needed once it is set up. Saving comes back here, so that a provider that was just ticked shows its steps ([#94](https://github.com/bfren/rivendell/issues/94)).
  - Under the form is a card for each provider, with the steps to set the zone up there in the order that works: let it in on the remote, check that home answers, what to paste, check that it copied the zone, then list its nameservers at the registrar. For Hurricane Electric the registrar comes before what to paste (§3.5).
  - The card is open until the provider serves the zone and the registrar lists its nameservers, because listing them is the last step ([#112](https://github.com/bfren/rivendell/issues/112)). Then it has a tick like the status card's, if all the provider's nameservers are green. If the registrar can't be checked, that doesn't keep it open.
  - While the provider isn't up to date with the zone, the card says why home BIND last refused it, if it did. One that is up to date shows no refusal, because it has nothing to copy, so BIND's log would never say that the problem was put right. BIND doesn't always say which zone a refusal was for. If it doesn't, the card says that it may be another one, and never shows it in place of something that is certainly about this zone ([#76](https://github.com/bfren/rivendell/issues/76)).
  - A button there makes a new key, such as after a leak or when the remote's address has changed. Nobody types a secret. A name is typed only for a provider that isn't a known one and sets it itself ([#69](https://github.com/bfren/rivendell/issues/69)).
- **Providers:** choose Hetzner or Hurricane Electric, or enter the NS names and addresses and transfer/notify IPs of another. Transfer and notify IPs left empty are stored empty and mean the nameserver addresses, so they follow a change to those. Only the IPv4 ones are notified, because home's BIND listens on IPv4 alone ([#67](https://github.com/bfren/rivendell/issues/67)).
- **Import:** paste a zone file or AXFR output (e.g. copied from FreeDNS's *axfr* view). It is canonicalised with `named-compilezone`, parsed, previewed and saved ([#17](https://github.com/bfren/rivendell/issues/17)).
  - It only adds new zones. Only the serial is kept from the old SOA record, and the other settings are the usual ones for a new zone.
  - The preview shows what will be published, what was left out or changed, and what BIND said about the file. It includes the final check that publishing does (§4.6). Importing sends exactly what was previewed, which is then read and checked again.
  - A record that can't be read, or breaks a rule (§4.6), is shown as an error, and nothing can be saved until the pasted text is put right.
  - Text with `$INCLUDE` or `$GENERATE` in it is refused. The first makes BIND read other files on the server and show parts of them in its errors, and the second can make millions of records from one line.
- **Activity** (v1.2): publishes, DDNS changes, status transitions.

How the pages work ([#16](https://github.com/bfren/rivendell/issues/16)):

- **Every response is a whole page.** Links and forms are plain HTML, and the browser loads each page itself, so that it shows its own progress and error pages ([#68](https://github.com/bfren/rivendell/issues/68)). htmx is only for changing records, and for fields that load their form again. It takes the part that it needs out of the whole page, so there are no fragments to keep in step with the pages.
- **A record is edited in its own row** ([#75](https://github.com/bfren/rivendell/issues/75)). The address doesn't change while its form is open.
  - Edit and Cancel swap only that row, and adding a record swaps only its card. Saving and deleting swap `#main`, because the serial, the status and other records can change too. Cancelling a refused save also swaps `#main`, because it can show errors on other records.
  - `site.js` scrolls so that the record stays where it was on the screen, unless part of its form would be off it. Then it scrolls just enough to show the whole form, or the field to type in if the form is too tall.
  - One form is open at a time, because saving would lose what was typed in another.
  - While a change is being saved, everything below the menu is blocked, and a popup says so if it takes more than a moment.
- **A popup says what a change did** ([#81](https://github.com/bfren/rivendell/issues/81)). The reply to a save is a redirect, which has no page to say it on, so it sets a cookie (`rivendell-done`) that `site.js` shows once and removes. If htmx gets an error or no answer, a popup says so and the page stays as it is, so that what was typed isn't lost. An error on a page that the browser loads itself is still a page of its own.
- **Tabler's script** ([#82](https://github.com/bfren/rivendell/issues/82), [#83](https://github.com/bfren/rivendell/issues/83)) puts a styled list over each select, asks before a delete, shows tooltips and makes text boxes grow. Each works on plain HTML: a list is still a real select, so forms are sent as before. `site.js` clears these up before htmx swaps and sets them up again after it.
- **A form is sent to the address that shows it.** If it is saved, the answer is a redirect to the next page. If it is refused, the answer is the same page with status 422, what was typed and what is wrong with it. Reloading then shows the form again.
- **One view renders every form**, from a list of fields that the handler builds.
- **The providers page** lists, adds and edits providers. It can't delete them yet, and the config snippets come in v1.2.
- **Restoring a version** ([#18](https://github.com/bfren/rivendell/issues/18)) asks first, then publishes the zone with that version's records and a new serial. Only the records come back, because a snapshot doesn't hold the SOA settings, default TTL or providers as data. If today's rules refuse a record, nothing changes and the page says which one and why.
- **Removing a zone** asks for a tick to say that the delegation has gone. The form doesn't use the registrar check (§4.8) yet.

### 4.10 Auth and request safety

- Caddy (LAN-only hostname, e.g. `rivendell.example.com`) asks for a password (basic auth), or uses forward-auth to Authentik. The password is the default because it needs nothing else to run, and the app isn't reachable from outside; Authentik adds single sign-on and two-factor login ([#65](https://github.com/bfren/rivendell/issues/65)). The app can be reached only over a Docker network that it shares with Caddy and nothing else (§3.2), so the identity headers can't be forged from elsewhere.
- The app serves HTTP only, because Caddy handles HTTPS. Merlin uses `CreateSlimBuilder`, which leaves Kestrel's HTTPS support out, and adding it with `UseKestrelHttpsConfiguration()` makes the binary about a third bigger (10.8 MB to 14.6 MB). So a local `launchSettings.json`, which git ignores, must have only an `http://` address, or the app won't start ([#12](https://github.com/bfren/rivendell/pull/12)).
- A change sent by another site is refused (`Hook.Csrf()`), because the browser adds the user's sign-in to it by itself. The check reads the `Sec-Fetch-Site` header, or `Origin` from an older browser, so it needs no token, cookie or key. A GET is never refused, so a GET must not change anything. Behind Caddy the app sees HTTP, so a browser too old to send `Sec-Fetch-Site` over HTTPS gets a 403: forwarded headers would fix that, but every current browser sends it.
- Single user means no roles. The app simply refuses requests without the proxy identity header, `X-authentik-username` unless `Rivendell__UserHeader` names another. The name is Authentik's, but either login sets it. Caddy must remove or replace that header in what browsers send. Only `/healthz` answers without it. The page that says so has no menu and loads no other file, because those would be refused too ([#66](https://github.com/bfren/rivendell/issues/66)).
- The menu shows the user's name, with no log out button: the login is the proxy's, and a browser can't reliably be made to forget a password (basic auth) before it is closed. A login with a session of its own isn't worth the work for one user ([#72](https://github.com/bfren/rivendell/issues/72)).
- A new route can't be left out of either check. The first is middleware (`Guard`), because it covers static files too. The second is a hook on the whole router.
- In the Development environment only, `Rivendell__DevUser` stands in for the header, to run the app without the proxy.

### 4.11 Layers

The app started on ASP.NET Core minimal APIs and RazorSlices, and moved to [Merlin](https://github.com/bfren/merlin) before v1 ([#47](https://github.com/bfren/rivendell/issues/47)). These rules made that cheap: only `Rivendell.Web` changed. They still hold:

1. **Handlers are plain functions** in `Rivendell.App`. They take a typed request and their dependencies and return `Task<Result<TViewModel>>`. Nothing from Merlin or ASP.NET appears outside `Rivendell.Web`.
2. **One route table** (`Routes`). Each ID in it has a type, such as `{zone:long}`, and Merlin checks when the app is built that the handler reads it as that type.
3. **The adapter passes on the text of a form**, and the handler in `Rivendell.App` parses it, because each problem has to go back beside its field with what was typed.
4. **Logic-free templates.** Views receive fully prepared view models (labels, CSS state, URLs already computed).
5. **One hook handles every failure** (`Respond.Failures`). It logs the failure, because nothing else will once it is a reply ([#50](https://github.com/bfren/rivendell/issues/50)). Its status comes from Merlin, from its kind, and a failure with no kind is the server's fault (500). Merlin leaves the message of a 5xx out of the reply, but here the only user is the owner, so the hook puts it back. Merlin's `Hook.ErrorPages` then makes the page, as it does for an address that doesn't exist and for an exception. A client that doesn't ask for HTML gets the problem as JSON.
6. **Background work** (publisher, status checks, DDNS) is plain `async` loops taking a `CancellationToken`, wrapped by a thin `IHostedService` in the adapter.

---

## 5. DDNS

### 5.1 Home IP (v1)

- **Detection (IPv4).** Every 60 s Rivendell asks the relay, at `http://10.18.7.1:8080`, which address home's tunnel comes from. The relay answers with the output of `wg show wg-rivendell endpoints`.
  - It listens only inside the tunnel, so WireGuard authenticates both ends and the remote has no public web service.
  - The relay must run the command for each request, not keep a copy. The request itself arrives through the tunnel, so WireGuard has already seen home's current address by then.
  - An address that isn't public counts as a failed check. It would mean that Docker on the remote had hidden the real one (§12).
  - The relay is a public machine, so its answer isn't trusted: the app waits 5 s at most, reads 1 kB at most and follows no redirects.
  - The address is the setting `Rivendell__Relay`.
- **IPv4 only.** No AAAA record needs DDNS, and neither the tunnel nor the app's container can see home's IPv6 address (§3.2). If one ever does, a script on the home host could send the address to the app instead ([#37](https://github.com/bfren/rivendell/issues/37)).
- **Trust.** The remote still decides which address is published, so whoever controls it could send visitors elsewhere. §5.3 stops them getting certificates for those names.
- **Debounce:** an address counts when it is the same as the last one seen, which is kept in the database. So a new address needs two checks, but after a restart one is enough if it hasn't changed. A failed check in between changes nothing.
- **Update:** every record with `ddns = 'home'` gets the new address. A single publish request is queued per affected zone. One that can't be published is logged and tried again at the next check, and doesn't stop the others.
- **Restoring an earlier version** (§4.9) also brings back the home address of that time. So each check must compare every DDNS record with the home IP, and not only act when the IP changes.
- **TTL:** 300 s is suggested for DDNS records (§4.6). End-to-end, a change usually reaches the providers within two minutes, and resolvers within TTL + 1 minute.
- **Editing a record** keeps the address it has in the database, unless another was typed, because home's address may have changed since the form was opened. One typed into a DDNS record is published, until the next check that finds home's address.
- **Ticking DDNS** on a record fills in the last home address seen, so that it is right as soon as it is saved. Unticking it before saving puts back the address and TTL that were there. A record that already used DDNS keeps home's address, because the one before it isn't saved. The address may have been seen only once, unlike one that a check publishes: it is shown before saving, and the next checks put it right if it was wrong ([#102](https://github.com/bfren/rivendell/issues/102)).
- AAAA records marked as DDNS are left alone. They are not deleted, and the editor no longer offers DDNS for them.
- A home IP change doesn't affect publishing at all. The tunnel re-establishes from home (keepalive), and the providers only ever see the remote's address.

### 5.2 Other clients (later, optional)

A dyndns2-compatible `/nic/update` endpoint, exposed only through the remote and proxied over the tunnel to the app. Each record has its own token (stored hashed), with rate limiting. This would need an extra forwarding rule and a small reverse proxy on the remote, and an exception to the rule that the tunnel reaches only BIND (§3.2). The rest of the UI stays LAN-only.

### 5.3 Certificates for DDNS names

Rivendell doesn't request certificates. Caddy does, through [docker-caddy-proxy](https://github.com/bfren/docker-caddy-proxy), which automates the DNS challenge. Whoever controls the remote could point a DDNS name at their own server and pass the HTTP challenge. CAA records ([RFC 8657](https://www.rfc-editor.org/rfc/rfc8657)) stop that, and Let's Encrypt has [honoured them since December 2022](https://community.letsencrypt.org/t/enabling-acme-caa-account-and-method-binding/189588). So each zone that holds DDNS records gets:

```
@  CAA  0 issue "letsencrypt.org; validationmethods=dns-01; accounturi=https://acme-v02.api.letsencrypt.org/acme/acct/<id>"
```

- **Every certificate in the zone must then use the DNS challenge and that account.** The proxy uses the HTTP challenge by default, so set `BF_PROXY_ACME_CHALLENGE=dns`, or `"challenge": "dns"` for each domain. A name whose certificate comes from elsewhere needs a CAA record of its own.
- **Each host name needs an `_acme-challenge` CNAME** in Rivendell, pointing to a zone that Hetzner hosts as primary (the proxy's `BF_PROXY_DNS_OVERRIDE_ZONE`). The proxy creates the challenge records through Hetzner's API, which can't write to Rivendell's own zones, because they are secondary there.
- **If the proxy's ACME account is replaced**, change the `accounturi` too, or renewals fail.
- This works only because every provider uses TSIG (§3.5). Otherwise the remote could forge the CAA record as well.

---

## 6. DNSSEC

This is v1.1 (§10). Until then every zone stays `off`: `named.conf` has the policy, but the app has no way to sign a zone.

### 6.1 Policy and timer rules

The `rivendell` policy (§3.4) has one ECDSA P-256 (algorithm 13) CSK with **unlimited lifetime**, and NSEC. The DS is entered at Namecheap once and never needs to change unless the key is lost or rolled deliberately.

The timers are chosen so that **signatures can never expire while the secondaries are still serving**:

| Timer | Value | Meaning |
|---|---|---|
| SOA expire | 28 days | Secondaries keep serving this long after losing contact with home (the tolerated home outage) |
| `signatures-refresh` | 30 days | BIND renews signatures when 30 days remain, so served signatures always have ≥ 30 days left |
| `signatures-validity` | 60 days | Upper bound on how long an outdated signed answer could be replayed |

The rule is **`signatures-refresh` ≥ SOA expire**. If expire is ever raised, raise refresh and validity with it.

The trade-off: a superseded record, such as an old DDNS address, remains *cryptographically* valid for up to 60 days if someone replays it. For a home setup that's an acceptable risk.

### 6.2 Lifecycle (driven from the zone's DNSSEC card)

| State | Action | Exit condition |
|---|---|---|
| off → **signing** | Render `dnssec-policy "rivendell"` for the zone; `rndc reconfig` | DNSKEY + RRSIG served by **every** provider NS |
| signing → **awaiting-ds** | UI shows DS (key tag, 13, 2, digest) to enter at Namecheap | DS visible at the parent and matching the key |
| awaiting-ds → **secure** | — | Check passes (also link to dnsviz.net) |
| secure → **unsigning** | User removes DS at Namecheap; wait, still `secure`, until it's gone + the parent DS TTL; then change state, which renders `dnssec-policy insecure` | BIND reports the zone unsigned |
| unsigning → off | Render `dnssec-policy none` | — |

**`unsigning` renders `insecure` at once**, so a zone enters that state only after the DS has gone from the parent and its TTL has passed. Until then it stays `secure`.

The UI enforces the order. The DS is never shown as "ready" until every provider serves signed data, and the zone never unsigns while a DS exists at the parent. Switching straight to `none` with a DS in place makes the zone bogus; `insecure` is BIND's graceful route.

---

## 7. Keys, secrets and backups

| Item | Where | Backup |
|---|---|---|
| SQLite DB, with the TSIG secrets | home volume | restic (already in place), kept as safe as a password |
| Rendered zone files / `zones.conf` | home volume | not needed (re-renderable from DB) |
| DNSSEC keys (`key-directory`) | **home only** | **restic to Storage Box: essential** |
| TSIG keys, one for each zone at each provider | the database, `zones.conf` + the provider | with the database |
| ntfy access token | `.env` on the remote | regenerate if lost |
| `rndc` key | home (app + BIND) | regenerate if lost |
| WireGuard private keys | each host | regenerate if lost |

The app makes the TSIG keys (§3.5). The `rivendell-setup` image makes the rndc and WireGuard keys, each on the machine that uses it, and never replaces one ([#65](https://github.com/bfren/rivendell/issues/65)). `.gitignore` leaves out `*.key`, everything mounted from `deploy/*/v/`, `deploy/**/keys/`, `deploy/**/wg/` and `deploy/**/*.env`.

---

## 8. Failure modes

| Failure | What happens | Mitigation |
|---|---|---|
| Home down / broadband outage | No edits or DDNS. Providers keep serving the signed zone for up to 28 days (SOA expire); signatures stay valid ≥ 30 days. | The remote's health check → ntfy |
| Home IP changes | Tunnel re-establishes; providers unaffected; DDNS republishes | §5 |
| The remote down | Providers can't refresh. They keep serving until expire; no updates reach them in the meantime | Monitoring; the remote holds no state, so rebuild from `deploy/relay` |
| The remote compromised | The attacker can stop updates reaching the providers, and choose the address of DDNS records. They can't reach anything at home except BIND (§3.2), change other records (§3.5) or get certificates (§5.3). | Rebuild the remote with new WireGuard keys; check the DDNS records |
| Bad data published | `named-checkzone` blocks syntax and integrity errors; semantic mistakes fixed via History → Restore | Snapshots on every publish |
| A provider stale or broken | Others keep answering; resolvers retry | Status pills, and ntfy from v1.2; remove its NS at the registrar if prolonged |
| Provider changes its transfer IPs | Its transfers are dropped by the remote's firewall | Status shows it stale; update the provider in Rivendell, and `SECONDARIES` on the remote |
| DNSSEC keys lost | Zone bogus until the DS is replaced | Back up `key-directory`. An emergency procedure is still to be written (v1.1) |
| DS at parent but zone unsigned | Zone bogus | Lifecycle state machine (§6.2) |
| Outage longer than 28 days | Secondaries stop answering (SERVFAIL); still not bogus, as signatures outlive expire | Raise expire (and the signature timers) if long absences are expected |

---

## 9. Migration (per domain)

Inventory first: for each domain, record its registrar, current DNS host, DNSSEC status, and anything currently updating DDNS records at the old host.

1. **DNSSEC elsewhere?** If the domain has a DS today, remove it at the registrar and wait for the parent TTL before going further.
2. **Import:** paste the current zone (e.g. from FreeDNS's *axfr* view) into Rivendell → preview → save. Start unsigned, with both providers.
3. **Hetzner secondary:** create it; Rivendell's status shows Hetzner in sync. Compare answers between the old host and Hetzner record by record, with `dig`: the app has no check for this.
4. **Registrar:** set NS to the **Hetzner names only**. Wait for the old delegation to age out (parent NS TTL plus the old host's NS TTL, often 1 day).
5. **Second provider:** add the zone there as a secondary of the remote. For Hurricane Electric, do step 6 first and then this straight away, because it refuses a zone until its nameservers are listed (§3.5). Hetzner answers meanwhile. If the zone is currently a FreeDNS *primary*, delete it from FreeDNS, but **only after step 4**. FreeDNS warns that a deleted zone still delegated to its nameservers can be claimed by any other FreeDNS user.
6. **Registrar:** NS = both providers' names. Check the status pills.
7. **DDNS:** retire whatever updates the old host and flag those records `ddns = 'home'`. Add the CAA record and the `_acme-challenge` names (§5.3).
8. **DNSSEC:** after a week of stable running, follow §6.2.

---

## 10. Delivery

### v1 (as soon as possible): enough to move domains off their current host

**On 23 December 2026 (0.4.1):** everything under *App* and *DDNS* is built. The whole path was tried on a spare domain ([#38](https://github.com/bfren/rivendell/issues/38)), and the first real domain has moved ([#39](https://github.com/bfren/rivendell/issues/39)). §12 lists what isn't recorded as confirmed.

- **Phase 0, plumbing:** relay container on the remote, WireGuard, home BIND on `10.18.7.2:5353`, a hand-written test zone on a spare domain, Hetzner and the second provider pulling through the remote, the remote's health check → ntfy, simulated home outage. Answers every §12 item except the DNSSEC ones.
- **App:**
  - Zones and records CRUD for A, AAAA, CNAME, MX, TXT, SRV and CAA, with validation.
  - Publish pipeline, NS generation, `zones.conf` rendering.
  - Import (needed for migration). Delegation NS and other record types are kept and published, but can't be edited yet (§4.4).
  - Snapshot on every publish, plus restore (the list and *Restore* button only; no diff view).
  - Status pills: home serial vs each provider, and the registrar's nameservers, which show when a migration is finished.
  - Zone file and checker views.
- **DDNS:** home IP detection and update. This is needed before migrating any domain whose records are currently updated by the old host.
- **Ship when:** a real domain is migrated (§9, steps 1–7) and has run for a week.

### v1.1: DNSSEC

Lifecycle state machine (§6.2), DS display, parent and signature checks. The DNSSEC items in §12 are confirmed on the spare domain first. Then §9 step 8 for each domain.

### v1.2: comfort

ntfy alerts from the app (provider stale, pending reload, signature expiry); snapshot diff view; provider config-snippets page (a zone's settings already show what to paste at each provider, §4.9); Activity page.

### v2: Sassy

- Restyle with Sassy in place of Tabler.

### Later (each optional)

Hetzner Cloud API provisioning; editing TLSA, SSHFP, HTTPS and delegation NS/DS; templates (Microsoft 365, …); dyndns2 endpoint for other clients.

---

## 11. Decisions

### Made

| Decision | Choice |
|---|---|
| Host | **Merlin**, from v1, so that it is tried in a real app before its 1.0 ([#47](https://github.com/bfren/rivendell/issues/47)) |
| CSS | Tabler for v1; **Sassy in v2** |
| AOT | Native AOT from day one |
| Templates | Merlin's, logic-free |
| Interactivity | htmx 4 |
| Data access | Microsoft.Data.Sqlite + hand-written mapping |
| DNS checks | `dig` |
| Signing | At home (§6) |
| Relay | on the remote, single container, no DNS software (§3.3) |
| Providers | Only those that support TSIG (§3.5) |
| Home network | WireGuard, BIND and the app share one container network, and the tunnel reaches only BIND (§3.2) |
| Home IP | Asked of the relay, inside the tunnel; IPv4 only (§5.1) |
| Home host | An arm64 machine |
| Tunnel subnet | `10.18.7.0/24`, on a WireGuard interface of its own (§3.2) |
| BIND image | [`bfren/bind`](https://github.com/bfren/docker-bind), on `alpine-s6`, pinned to a minor version so that it gets only fixes. ISC's image has no arm64 version ([#36](https://github.com/bfren/rivendell/issues/36)) |

### Still open (none blocks starting)

1. **Hetzner provisioning:** manual in the Console for now; API later.
2. **Second provider:** Hurricane Electric, LEDNS or another that supports TSIG (§3.5). Needed before a real domain moves.

---

## 12. Verify before relying

Phase 0 must confirm each of these.

- [x] Hetzner secondary zones: exact NS names to publish and the **source IPs of their SOA/AXFR queries**. *Confirmed 22 December 2026 with a real zone ([#69](https://github.com/bfren/rivendell/issues/69)): the names and addresses in §3.5. It transfers from its nameservers' own addresses.*
- [ ] Hetzner accepts NOTIFY arriving from the remote's IP (masqueraded), keyed with TSIG.
- [ ] Hetzner serves a **pre-signed** zone correctly (DNSKEY, RRSIG, NSEC intact).
- [ ] Second provider: **TSIG on transfers**, and the algorithm; whether it accepts a NOTIFY signed with the key; which NS names serve secondary zones; source IPs of their transfers; whether they react to NOTIFY, at which IP and how often; pre-signed DNSSEC served correctly. *Hurricane Electric, seen with a real zone on 22 December 2026 ([#69](https://github.com/bfren/rivendell/issues/69)): transfers work with TSIG (hmac-sha256) and come from 216.218.133.2 (`slave.dns.he.net`), and `ns1.he.net` to `ns5.he.net` serve the zone. The rest is still to be checked.*
- [ ] Hurricane Electric: the exact error for a zone whose nameservers aren't listed at the registrar, whether one of the five is enough, and whether another account could claim the zone while it is listed but not added ([#112](https://github.com/bfren/rivendell/issues/112)). *It refused such a zone on 23 December 2026. [A user quoted the error in 2020](https://discourse.mailinabox.email/t/secondary-ns-on-hurricane-electric/6405) as "You must delegate to one of the slave nameservers".*
- [ ] 1984: whether slave zones support TSIG. If not, it can't be used (§3.5).
- [ ] BIND 9.20 accepts the `rivendell` policy values (`signatures-refresh P30D` with `signatures-validity P60D`) and `inline-signing yes` with `dnssec-policy none`; policy changes via re-rendered config + `rndc reconfig` behave as expected. *`named-checkconf` 9.20.30 accepts the configuration (19 December 2026); the behaviour is still to be tested.*
- [x] BIND: `also-notify { <ip> key "<name>"; }`, and `notify-source 10.18.7.2` with the tunnel route. *Confirmed 20 December 2026 with BIND 9.20.30 at both ends (`scripts/deploy-check.ps1`): NOTIFY arrives from the relay's address, signed with the key.*
- [x] BIND loads a key that is new in `zones.conf` with `rndc reconfig` alone, uses a new secret for the same name, and refuses a key that is removed. *Confirmed 22 December 2026 with BIND 9.20.30; the first is tested in `Tests.Rivendell.Bind`.*
- [ ] `rndc zonestatus` output fields for inline-signed zones (unsigned vs signed serial).
- [x] `named-checkzone` flags that restrict integrity checks to in-zone data (no network). *`-i local`. The default, `full`, looks up the targets of MX, SRV and NS records outside the zone. Confirmed 19 December 2026 with BIND 9.20.30, and tested in `Tests.Rivendell.Bind`.*
- [ ] Relay container: provider source IPs survive Docker's port publishing (iptables DNAT, not the userland proxy), so the `@secondaries` filter works inside the container. The same for UDP 51820, or the relay would report the wrong home address (§5.1). *Both hold between two local Docker hosts (20 December 2026, `scripts/deploy-check.ps1`); the remote itself is still to be checked.*
- [x] The rules at both ends (§3.2, §3.3), with real WireGuard and BIND 9.20.30 in local containers. *Confirmed 20 December 2026. A provider's queries and transfers reach BIND, and other addresses get no answer. From the relay, the app and other ports in home's network can't be reached. Caddy reaches only the app. NOTIFY leaves from the relay's address. The relay reports home's new port at once after it changes. A flood of 1,151 queries from one port in 3 s is cut to 99, but all of one got through with the limit after the established rule.*
- [ ] WireGuard's container starts on a machine with AppArmor's profile for `wg-quick`, as Ubuntu 26.04 has. *In a privileged container on GitHub's runner, that profile stopped `wg-quick` (22 December 2026), so the workflow removes it there. On a real machine Docker's own profile should apply instead; still to be checked.*
- [x] The health check's test (§3.3). *Confirmed 20 December 2026 with dig 9.20.30: it passes when home answers, and fails when BIND refuses, when BIND is stopped and when home is gone.*
- [x] The relay's hardening. *Confirmed 20 December 2026: `bfren/alpine-s6` starts with only `NET_ADMIN` and with `no-new-privileges`, and can then load rules and make a WireGuard interface. With a read-only root it fails.*
- [x] AOT spike, linux-musl-x64: a `CreateSlimBuilder` app with one RazorSlice, Microsoft.Data.Sqlite and Pure.DI publishes with zero AOT warnings, and the SQLite native library loads on Alpine. *Confirmed 19 December 2026 with `scripts/aot-check.ps1` (.NET 11.0.1, SQLite 3.53.4, dig 9.20.30). Needed Wrap 3.0 (§4.1).*
- [x] AOT spike, linux-musl-arm64: the same check, run on an arm64 machine. *Confirmed 19 December 2026 with `scripts/aot-check.ps1 -Platform linux/arm64`, on an arm64 Mac with Colima (SQLite 3.53.4, dig 9.20.30). Nothing needed fixing.*
- [x] htmx 4: how it passes attributes down and handles non-2xx responses (validation errors rendered into the form). *Without `:inherited`, htmx 4 doesn't pass an attribute down. It swaps in every response except 204 and 304, whatever the status, so a 422 needs no setting. Confirmed 19 December 2026 with htmx 4.0.2 in Edge, against the AOT build.*
- [ ] The second provider serves a 60 s TTL unchanged.
- [ ] Namecheap: DNSSEC available for each TLD in use.
- [x] ISC container image: *`internetsystemsconsortium/bind9:9.20` is for amd64 only (20 December 2026), so it isn't used (§11).*

---

## 13. References

- BIND 9.20 ARM: <https://bind9.readthedocs.io/en/stable/>
- ISC KB, DNSSEC key and signing policy: <https://kb.isc.org/docs/dnssec-key-and-signing-policy>
- ISC KB, `dnssec-policy` requires inline-signing or dynamic DNS: <https://kb.isc.org/docs/dnssec-policy-requires-dynamic-dns-or-inline-signing>
- Hetzner DNS, configuring secondary zones: <https://docs.hetzner.com/networking/dns/howto-secondary-zones/dns-software>
- Hetzner DNS, nameservers and TSIG algorithms: <https://docs.hetzner.com/networking/dns/overview>
- Namecheap, DNSSEC for domains on custom DNS: <https://www.namecheap.com/support/knowledgebase/article.aspx/9722/2232/managing-dnssec-for-domains-pointed-to-custom-dns>
- deSEC forum, secondary support discussion: <https://talk.desec.io/t/dns-secondary-support/41>
- RFC 2181 (RRset TTLs, CNAME targets), RFC 7505 (null MX), RFC 1996 (NOTIFY), RFC 1995 (IXFR)

# Rivendell — design

*Draft 3 — 19 December 2026*

Rivendell is a small, self-hosted web interface for managing authoritative DNS zones. Its zone editor works much like 1984 FreeDNS. The zones live on a **hidden primary** BIND server on the home network, which also signs them. They are served to the world only by external secondary providers (Hetzner, 1984). Those providers reach home through a public relay (galadriel) that forwards packets and holds no DNS data of its own.

Like the Hidden Valley, the source of truth is never visible from outside. Only its messengers are.

### Changes since draft 2

- Stack decided (§4.1): ASP.NET Core + RazorSlices + htmx 4 + Tabler, Native AOT from day one, plain ADO.NET on SQLite.
- Merlin and Sassy are explicitly **v2**. §4.11 sets the rules that keep that move cheap.
- Delivery is re-cut into **v1 / v1.1 / v2** (§10), with v1 being the minimum needed to move domains off their current host.

### Changes since draft 1

- Signing now happens **at home**, with a signature policy tuned to outlast the secondaries' SOA expire.
- Galadriel is reduced to **WireGuard + nftables + a health check**. It runs no BIND and holds no zones or keys.
- Home BIND listens **only on the tunnel address, port 5353**.
- Migration steps are generic, not tied to a specific domain.

---

## 1. Scope

### Goals

- A FreeDNS-style editor: zones list; records grouped by type; inline edit and delete; type-specific input fields; history with restore.
- A **hidden primary at home**: no inbound ports opened at home; nothing listening on the LAN.
- Publishing to **multiple external secondaries** by standard NOTIFY + AXFR/IXFR. Initial targets are Hetzner and 1984.
- **DDNS** for records that point at home, coping with a changing home IP.
- **DNSSEC**, signed at home, with DS records entered manually at Namecheap.
- A clear **publishing status** per zone: has every provider got the latest serial?
- **Single user**, behind Authentik.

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
│  browser ──► Caddy + Authentik ──► Rivendell app                 │
│                                     │ writes zone files          │
│                                     │ named-checkzone            │
│                                     │ rndc (loopback)            │
│                                     ▼                            │
│                     BIND: hidden primary + inline signer         │
│                     DNS listener: 10.99.0.2:5353 only            │
│                                     │                            │
└─────────────────────────────────────┼────────────────────────────┘
                                      │ WireGuard (started from home)
                                      │ only routes: galadriel + provider IPs
                                      ▼
                galadriel (public IPv4) — no DNS software
                nftables: provider IPs → :53  ⇒  DNAT to 10.99.0.2:5353
                          home → providers    ⇒  masquerade as galadriel
                health check → ntfy if home stops answering
                                      │
                     ┌────────────────┴────────────────┐
                     ▼                                 ▼
              Hetzner DNS secondary              1984 FreeDNS slave
              primary = galadriel IP, TSIG       primary = galadriel IP
                     └──────────── NS at registrar ────┘
                                (Namecheap, + DS)
```

The providers believe their primary is galadriel. Every packet they send there is passed down the tunnel, and **home BIND answers it**. Galadriel never parses DNS. If home is off, the providers' requests get no reply, exactly as with a router port-forward to a switched-off server.

### Why this shape

| Decision | Reason |
|---|---|
| Hidden primary + signer at home | One source of truth, with keys that never leave the house. |
| Galadriel as packet forwarder, not a DNS server | It gives the providers a stable public address and hides the home IP (which may change), without exposing home or holding any state. With signing at home, a relaying BIND on galadriel would add nothing. |
| No cache or relay copy on galadriel | The secondaries are the cache. They keep serving their full copy until SOA expire. A galadriel cache answering their SOA checks would reset their expire timers and keep them serving indefinitely, even after signatures lapse. |
| Database as source of truth; zone files rendered from it | This gives record IDs, history and restore, templates and validation before anything reaches BIND. It avoids the BIND journal and freeze/thaw that dynamic zones need. |
| IPv4-only transfer path | Providers are configured with galadriel's IPv4 address. One address family keeps the forwarding rules and ACLs simple. (The providers still serve the zone over both IPv4 and IPv6.) |

### Data flow for one change

1. User saves a record. The app validates it, bumps the serial, renders the zone file, runs `named-checkzone`, swaps the file into place atomically, stores a snapshot and commits.
2. `rndc reload <zone>`. BIND re-signs the changed data inline and sends NOTIFY to each provider. NOTIFY leaves through the tunnel and is masqueraded as galadriel.
3. Each provider queries galadriel for the SOA, then IXFR/AXFR. Galadriel DNATs this to home BIND, which answers with the signed zone.
4. The status checker sees the new serial on every provider nameserver.

---

## 3. Infrastructure

### 3.1 Versions

- **BIND 9.20** (current stable/ESV; 9.18 reached end of life in June 2026).
- BIND runs with **host networking** at home. Source addresses matter for ACLs and NOTIFY.

### 3.2 WireGuard

The tunnel subnet is a placeholder. Pick one that clashes with nothing on the LAN or existing WireGuard networks.

`home: /etc/wireguard/wg-rivendell.conf`
```ini
[Interface]
Address    = 10.99.0.2/32
PrivateKey = <home-private>

[Peer]                         # galadriel
PublicKey           = <galadriel-public>
Endpoint            = <galadriel-ipv4>:51820
# Only galadriel's tunnel address and the providers' transfer IPs go through the tunnel.
# Never include galadriel's public IP here (routing loop) or 0.0.0.0/0.
AllowedIPs          = 10.99.0.1/32, 93.95.224.6/32, 213.239.242.238/32, 213.133.100.103/32, 193.47.99.3/32
PersistentKeepalive = 25       # keeps NAT open; re-establishes after a home IP change
```

`galadriel: /etc/wireguard/wg-rivendell.conf`
```ini
[Interface]
Address    = 10.99.0.1/32
ListenPort = 51820
PrivateKey = <galadriel-private>

[Peer]                         # home — deliberately no Endpoint
PublicKey  = <home-public>
AllowedIPs = 10.99.0.2/32
```

Use `wg-quick` on the hosts (not in containers) so host-networked BIND can bind to `10.99.0.2`.

Because the provider IPs are in home's `AllowedIPs`, two things follow:

- **Replies to forwarded requests** go back through the tunnel, not out of the home connection.
- **WireGuard accepts the forwarded packets** with their real provider source addresses.

So home BIND sees each provider's real IP, which keeps ACLs meaningful.

### 3.3 Galadriel (forwarder only)

```sh
# /etc/sysctl.d/90-rivendell.conf
net.ipv4.ip_forward = 1
```

```
# /etc/nftables.d/rivendell.nft
table ip rivendell {
    set secondaries {
        type ipv4_addr
        elements = { 93.95.224.6, 213.239.242.238, 213.133.100.103, 193.47.99.3 }  # confirm (§12)
    }

    chain prerouting {
        type nat hook prerouting priority dstnat;
        iifname "eth0" ip saddr @secondaries meta l4proto { tcp, udp } th dport 53 \
            dnat to 10.99.0.2:5353
    }

    chain forward {
        type filter hook forward priority filter; policy drop;
        ct state established,related accept
        iifname "eth0" oifname "wg-rivendell" ip saddr @secondaries ip daddr 10.99.0.2 \
            meta l4proto { tcp, udp } th dport 5353 accept
        iifname "wg-rivendell" oifname "eth0" ip saddr 10.99.0.2 ip daddr @secondaries accept
    }

    chain postrouting {
        type nat hook postrouting priority srcnat;
        iifname "wg-rivendell" oifname "eth0" ip saddr 10.99.0.2 masquerade
    }
}
```

- The **masquerade** applies only to traffic home *starts* (NOTIFY). It makes NOTIFY come from galadriel's IP, which is the address the providers transfer from. Replies to forwarded requests are un-NATed by conntrack automatically.
- **Hetzner Cloud firewall:** allow UDP 51820 from anywhere, TCP/UDP 53 from the `secondaries` addresses only, and SSH as now.
- **Docker caveat:** if galadriel runs Docker, its iptables-nft rules share these hooks. Check that the `forward` policy and priorities don't conflict, or put the filter rules in `DOCKER-USER`.
- **Health check:** a systemd timer every 5 minutes runs `dig +short @10.99.0.2 -p 5353 SOA <canary zone>`. It sends an ntfy alert after 3 consecutive failures and again on recovery. This is the only way you'll hear about a home outage, because the app itself is at home.
- **IP echo for DDNS** (§5): a minimal HTTPS endpoint on galadriel that returns the caller's address. If galadriel runs Caddy: `respond {remote_host}`.

#### Packaging: a single container

Everything above can run in one container ("relay"), so galadriel needs only Docker and a kernel with WireGuard built in (Linux ≥ 5.6). The tunnel interface, nftables table and health-check loop all live in the **container's own network namespace**. Nothing is installed on the host.

```yaml
services:
  relay:
    image: bfren/rivendell-relay          # Alpine + s6: wireguard-tools, nftables, bind-tools (dig), curl
    cap_add:
      - NET_ADMIN
    sysctls:
      - net.ipv4.ip_forward=1
    ports:
      - "<galadriel-ipv4>:51820:51820/udp"
      - "<galadriel-ipv4>:53:53/udp"     # bind to the public IP explicitly: avoids clashing
      - "<galadriel-ipv4>:53:53/tcp"     # with systemd-resolved's stub listener on :53
    networks:
      relay:
        ipv4_address: 172.30.53.2          # static: avoids stale UDP conntrack entries after restarts
    environment:
      - SECONDARIES=93.95.224.6,213.239.242.238,213.133.100.103,193.47.99.3
      - HOME_TUNNEL_IP=10.99.0.2
      - HOME_PORT=5353
      - CANARY_ZONE=example.com
      - NTFY_URL=https://ntfy.example/rivendell
    volumes:
      - ./wg:/etc/wireguard:ro             # wg-rivendell.conf (private key)
    restart: unless-stopped

networks:
  relay:
    ipam:
      config:
        - subnet: 172.30.53.0/29
```

- Inbound: provider → galadriel:53 → Docker publishes it into the container → container nftables DNAT → WireGuard → home. With Docker's iptables publishing, external source IPs are preserved, so filtering on `@secondaries` still works inside the container (verify, §12).
- Outbound NOTIFY: home → WireGuard → container masquerade → Docker masquerade → leaves from galadriel's IP.
- In the container, `eth0` in the nftables rules is the container's own interface. The rules are otherwise unchanged.
- The image is generated from the environment at start-up: the nftables set is built from `SECONDARIES`; `HOME_TUNNEL_IP` and `HOME_PORT` define the DNAT target.
- The home side can be containerised the same way, with BIND sharing the WireGuard container's network namespace (`network_mode: service:wg`) so it can bind to `10.99.0.2`.

The same provider IP list appears in galadriel's nftables set, home's `AllowedIPs` and home BIND's ACLs. The app renders all three from its provider table on a *Providers → Config snippets* page, so they stay consistent. Galadriel's copy is pasted in by hand; it rarely changes.

### 3.4 Home BIND (primary + signer)

```
options {
    directory "/var/cache/bind";
    listen-on port 5353 { 10.99.0.2; };          // the only DNS listener: no LAN, no port 53
    listen-on-v6 { none; };
    recursion no;
    dnssec-validation no;
    allow-query    { secondaries; 10.99.0.2; };   // providers + local status checks
    allow-transfer { none; };                     // overridden per zone
    notify explicit;                              // only also-notify targets
    notify-source 10.99.0.2;                      // leaves via the tunnel, masqueraded by galadriel
    key-directory "/var/lib/bind/keys";
};

acl "secondaries" { 93.95.224.6; 213.239.242.238; 213.133.100.103; 193.47.99.3; };   // rendered

include "/etc/bind/keys/hetzner-xfr.key";
include "/etc/bind/keys/rndc.key";

controls {
    inet 127.0.0.1 port 953 allow { 127.0.0.1; } keys { "rndc-key"; };
};

dnssec-policy "rivendell" {
    keys { csk lifetime unlimited algorithm ecdsap256sha256; };
    signatures-validity        P60D;
    signatures-validity-dnskey P60D;
    signatures-refresh         P30D;   // must be ≥ SOA expire (§6.1)
};

include "/var/lib/rivendell/bind/zones.conf";    // rendered by Rivendell
```

Rendered `zones.conf`, one block per zone:

```
zone "example.com" {
    type primary;
    file "/var/lib/rivendell/bind/zones/example.com.db";
    inline-signing yes;                         // always on; harmless while unsigned
    dnssec-policy none;                         // "rivendell" when DNSSEC is enabled (§6)
    allow-transfer { key "hetzner-xfr"; 93.95.224.6; };
    also-notify {
        213.239.242.238 key "hetzner-xfr";
        213.133.100.103 key "hetzner-xfr";
        193.47.99.3     key "hetzner-xfr";
        93.95.224.6;                            // confirm 1984's NOTIFY target (§12)
    };
};
```

Notes:

- **Port clash:** none. The listener is a tunnel address on 5353, so Pi-hole on port 53 doesn't matter, whatever host this runs on.
- **Transfer access.** A provider with a TSIG key is allowed by key only, and one without by its transfer addresses.
- **App/BIND split.** The app owns the unsigned zone file and BIND only reads it. For a signed zone, BIND writes its signed copy and journals (`*.signed`, `*.jnl`, `*.jbk`) beside it. If it can't, it never signs the zone, but keeps serving it and only logs an error. For a zone with `dnssec-policy none` it writes nothing there. So the app creates `zones/` writable by its group, `www` (GID 1000), and BIND's user must be in that group. Compose's `group_add` is enough only if the container starts as that user: `named -u` takes its groups from `/etc/group` instead, so there the user must be added to a group 1000 in the image. BIND can write only in `zones/`, so it can't replace `zones.conf`, and the app can delete BIND's files because it owns the folder. A `zones/` folder that is already there keeps its mode: run `chmod g+w` on it once. Running BIND as the app's own user would be simpler, but would let it change all the app's files ([#28](https://github.com/bfren/rivendell/issues/28)).
- **Shared tooling.** The app and BIND share `/var/lib/rivendell/bind`. The app image has BIND's tools but never runs `named`. Both must see the directory at the same path, because `zones.conf` holds full paths. The app's `rndc` uses the key in `/etc/bind/rndc.key`, which must be mounted there and readable by the app's user, `www` (UID 1000): the image has none. The folder belongs to `www` in the image. If it is mounted from the host, its owner must be set there: the app doesn't change it at start-up, because that would take BIND's own files too.
- **The app never needs a DNS listener.** It controls BIND over rndc on loopback. It reads the served (signed) serial with a local SOA query to `10.99.0.2:5353`.
- **Local resolution.** Because inline signing serves the *signed* zone, an Unbound stub to home BIND would validate correctly. It isn't needed, though: LAN clients resolve through the public path.

### 3.5 External secondaries

| | Hetzner DNS (Hetzner Console) | 1984 FreeDNS |
|---|---|---|
| Set-up | Create a *secondary* zone. Primary = galadriel IPv4, port 53. TSIG `hetzner-xfr` (hmac-sha256). Scriptable via Cloud API (`mode: secondary`). | "Add slave zone". Master = galadriel IPv4. |
| Pulls from | Hetzner secondary NS addresses (confirm) | 93.95.224.6 (axfr.1984.is) |
| Auth | TSIG + source IP (galadriel firewall) | Source IP only (TSIG support unknown) |
| NS names to publish | As shown in the Console for the secondary zone (docs list ns1.first-ns.de, robotns2.second-ns.de, robotns3.second-ns.com; confirm) | ns0.1984.is, ns1.1984.is, ns2.1984.is, ns1.1984hosting.com, ns2.1984hosting.com (confirm for slave zones) |
| Constraint | The zone's NS records must include Hetzner's nameservers. | — |
| Pre-signed DNSSEC | Unverified: test in Phase 0 | Unverified: test in Phase 0 |

1984 also offers a "failover master" for slave zones, which keeps a zone alive beyond SOA expire if the master disappears. That's optional insurance once things are stable.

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
| Host (v1) | ASP.NET Core minimal APIs via `WebApplication.CreateSlimBuilder` |
| Host (v2) | **Merlin**. v1 is structured so the swap touches only the adapter layer and templates (§4.11). |
| HTML templates | RazorSlices (AOT- and trim-compatible with minimal APIs; pre-1.0, so pin the version). Templates are logic-free. |
| Interactivity | htmx 4, vendored and pinned (no CDN) |
| CSS (v1) | Tabler (MIT), vendored and pinned. **Sassy in v2.** |
| Icons | Bootstrap Icons, vendored SVG sprite |
| Style | Functional core, imperative shell; Wrap `Result`/`Maybe` throughout. Needs **Wrap 3.0** (currently `3.0.0-rc.2`): 2.0.0 fails the AOT publish with a trim warning (IL2090 in `F.Format`). |
| Storage | SQLite (WAL) via **Microsoft.Data.Sqlite with hand-written mapping functions** (no Dapper: its AOT generator's status on current .NET is unclear, and six tables don't need it) |
| DI | None: `Composition` builds the few objects the host needs by hand. Pure.DI was dropped, because it put its whole API, with 250 broken doc links, into our assembly for very little wiring. DryIoc was tried, and gives trim and AOT warnings ([#20](https://github.com/bfren/rivendell/issues/20)) |
| DNS status checks | `dig` as a process (alongside `named-checkzone`, `named-compilezone` and `rndc`) |
| Auth | Caddy forward-auth to Authentik; app trusts identity headers only from the proxy. Antiforgery tokens from ASP.NET Core, which work under Native AOT |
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
│  ├─ Rivendell.Bind/       effects: zone file IO, named-checkzone, rndc, dig
│  ├─ Rivendell.Data/       effects: SQLite (Microsoft.Data.Sqlite), migrations, mapping functions
│  ├─ Rivendell.App/        use cases: host-agnostic handlers, view models, background loops
│  └─ Rivendell.Web/        ASP.NET adapter only: route table, form parsing, Result → IResult, RazorSlices, hosting
├─ tests/
│  ├─ Tests.Rivendell.Domain/   round-trip, validation and golden-file tests (no IO)
│  ├─ Tests.Rivendell.Data/     migrations, zones, providers and snapshots, on real SQLite files
│  ├─ Tests.Rivendell.App/      handlers with substituted effects
│  ├─ Tests.Rivendell.Web/      turning a Result into a response
│  └─ Tests.Rivendell.Bind/     file handling, and the rendered files against real BIND in a container (needs Docker)
└─ deploy/
   ├─ home/        compose.yml, named.conf, Caddyfile snippet
   ├─ relay/       Dockerfile (bfren/rivendell-relay), compose.yml, nft template, health check
   └─ wireguard/   *.conf.example
```

`Rivendell.Domain` has no IO and no clock. Time, the current serial and so on are passed in. `Rivendell.App` references no ASP.NET types. In v2, `Rivendell.Web` is replaced by a Merlin adapter project and nothing else changes except the templates.

Shared files (EditorConfig, build settings, workspace, GitHub workflows) follow the other bfren .NET repositories. Rivendell has no `Pack.csproj` or `publish.yml`, because it ships as a container and not as NuGet packages ([#8](https://github.com/bfren/rivendell/issues/8)).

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
    name          TEXT NOT NULL UNIQUE, -- 'Hetzner', '1984'
    ns_names      TEXT NOT NULL,        -- JSON array of FQDNs (published as NS)
    ns_addresses  TEXT NOT NULL,        -- JSON array (status checks)
    transfer_ips  TEXT NOT NULL,        -- JSON array (ACLs, AllowedIPs, nftables set)
    notify_ips    TEXT NOT NULL,        -- JSON array (also-notify)
    tsig_key      TEXT NULL             -- key *name* only; secret lives in a key file
);

CREATE TABLE zone_provider (
    zone_id     INTEGER NOT NULL REFERENCES zone(id) ON DELETE CASCADE,
    provider_id INTEGER NOT NULL REFERENCES provider(id),
    position    INTEGER NOT NULL,   -- the first provider's first nameserver is the MNAME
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
-- e.g. 'home.ipv4', 'home.ipv6', 'home.ip.checked_at'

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

Secrets (TSIG, rndc, WireGuard and DNSSEC keys) are **never** stored in SQLite or git. They live in key files (mode 0600) mounted into the containers. The database refers to keys by name only.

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
                          ImmutableArray<Provider> Providers, ImmutableArray<Record> Records);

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
ConfigSnippets RenderProviderSnippets(IEnumerable<Provider> providers); // ACL, AllowedIPs, nft set
```

`Ns` and `Raw` are in the domain from v1, although the v1 editor can't add or edit them (§10). Without them, importing a zone that holds a delegation, TLSA or SSHFP record would fail or lose that record ([#4](https://github.com/bfren/rivendell/issues/4)).

### 4.5 Publish pipeline

All writes, whether from UI edits, DDNS, restores or imports, go through **one** publisher. It is a background service reading a `Channel<PublishRequest>`, so publishes for the same zone are serialised. Several DDNS triggers that arrive together collapse into one publish.

```
Publish(zoneId, change):
  1. BEGIN transaction
  2. Load zone + records; apply change in memory                 → Result<Zone>
  3. Validate                                                     (pure; any errors → one Failure, problems back to UI)
  4. serial = Serial.Next(zone.Serial, today)
  5. text   = ZoneFile.Render(zone with serial)                   (pure)
  6. Save change + serial + snapshot + "pending reload"           (not committed yet)
  7. Write text to zones/<zone>.db.tmp; named-checkzone it        (fail → rollback; show checker output)
     Copy current → .prev; rename .tmp → current                  (there is always a file for BIND to read)
     If zones.conf changes too: the same, with named-checkconf    (fail → rollback; restore the zone's .prev)
  8. COMMIT                                                       (fail → restore each .prev)
  9. rndc reconfig, if zones.conf changed; rndc reload <zone>     (fail → still "pending reload"; retried)
     Clear "pending reload"
 10. Trigger status check
```

Using Wrap, steps 2–9 form one railway: each step returns a `Result`, and the first failure stops the chain and carries a typed error back to the UI. Saving comes before the files, so once they are in place only the commit can fail.

**Sync** runs at start-up and every minute, on the same background service. It rewrites any file that doesn't match the database, such as after a crash between steps 7 and 8, then tells BIND about every zone that is pending. "Pending reload" is saved with the change itself, so a crash or restart before step 9 can't lose it ([#11](https://github.com/bfren/rivendell/issues/11)).

**`rndc reload` only queues the work**, so it succeeds even if BIND then refuses the file. Step 7 makes that unlikely, and the "Loaded" status check (§4.8) is what confirms it.

**`zones.conf` can't be checked alone**, because the TSIG keys and DNSSEC policy it names are defined in `named.conf`. The app checks it through a temporary file that defines them with made-up values, so it never needs the secrets.

**Zone-level changes** (add or remove a zone, change which providers serve it, toggle DNSSEC policy) go through the same steps, and change `zones.conf`. A removed zone's files are deleted once BIND has dropped it. Removing a zone is only allowed after the delegation has been removed at the registrar (the UI warns and checks).

**The editor shows each problem beside its field.** The single `Failure` from step 3 holds the list of problems in its arguments, so it still says which record and field each one is about ([#16](https://github.com/bfren/rivendell/issues/16)).

**Adding a provider** also goes through the publisher, but publishes nothing, because no zone uses it yet. A zone's providers are read again when its change is made, so an old copy is never published.

**Changing a provider's own details** (its nameservers, addresses or TSIG key) publishes every zone that uses it, because those details are in the zone files and `zones.conf`. It is one change: one transaction saves the provider and takes every zone through steps 3–7, saving them all before the first file is touched, and `zones.conf` is written once. If any zone fails, nothing is saved and every file is put back. In step 9, a zone that can't be reloaded stays pending and the others are still reloaded ([#13](https://github.com/bfren/rivendell/issues/13)).

### 4.6 Validation rules

Errors block publishing. Warnings are shown but allowed. `Validate` returns both lists, each problem naming its record and field (§4.4), and the publish pipeline turns any errors into a single `Failure` ([#5](https://github.com/bfren/rivendell/issues/5)).

- **Owner names:** the UI accepts `www`, `www.example.com` or `www.example.com.`, and an empty name for the zone itself. Labels of 1–63 octets; the whole name at most 253; letters, digits and hyphen, plus `_` for service labels; `*` only as the whole leftmost label.
- **Host names:** the owners of A, AAAA and MX records, the targets of MX, SRV and NS, the providers' nameservers and the domain of the SOA contact can't have underscores, or a hyphen at either end of a label. BIND refuses to load the whole zone otherwise.
- **Targets:** stored absolute. The UI accepts `host`, `host.example.com` or `host.example.com.` and normalises, which prevents the classic missing-dot bug. A name with no dot is relative to the zone; a name with a dot is already complete, so `a.b` in `example.com` is `a.b.`, not `a.b.example.com.`.
- **CNAME:** not at the apex; nothing else may exist at the same name; at most one CNAME per name.
- **Apex NS:** generated from providers and never user-editable. User NS records are allowed only *below* the apex (delegations). Warn when a delegation needs glue and has none.
- **MX/SRV/NS targets:** must be names, not IP literals. Warn if the target is a CNAME inside this zone (RFC 2181 §10.3). Null MX `0 .` is allowed (RFC 7505).
- **RRset TTL consistency:** every record in an RRset (same name and type) shares one TTL (RFC 2181 §5.2). A record whose TTL differs is refused, and the form then offers to change the whole set.
- **Duplicates:** an identical name/type/rdata is rejected.
- **TXT:** any length. It is split into ≤255-octet strings on render, with `"` and `\` escaped. Several strings are joined into one when parsed, as SPF and DKIM need. That changes a record that uses them as separate values, such as DNS-SD's `"a=1" "b=2"`, so the import preview warns about any record with several strings that total 255 octets or less ([#7](https://github.com/bfren/rivendell/pull/7)).
- **CAA:** flags 0 or 128; tags `issue`, `issuewild` and `iodef` get guided fields; others go through `Raw`.
- **TTL:** one of 60, 120, 300, 900, 1800, 3600, 10800, 21600 or 86400 (the choices 1984 offers, plus 60). Any other value is an error. DDNS records default to 300. Import rounds other values down to the nearest of these (or up to 60) and shows the change in the preview.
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
| Loaded | `rndc zonestatus <zone>` | loaded (unsigned) serial = DB serial |
| Served | SOA query to `10.99.0.2:5353` | served serial known (the reference for providers) |
| Each provider NS | SOA query to each NS address (v4 + v6) | serial = served serial |
| Registrar | NS at the parent, asking the parent's own servers | matches the zone's generated NS set |
| DNSSEC (if on) | DNSKEY at home; DS via resolver; RRSIG expiry | DS matches the key; signatures valid > 7 days |

The UI shows per-zone pills: `Home ✓ · Hetzner 3/3 ✓ · 1984 5/5 ✓ · Registrar ✓ · DNSSEC ✓`. The zone's page has the details. Each mark is one of:

- **✓** it matches.
- **✗** it differs. For the registrar this is normal partway through a migration (§9), so the page says which nameservers to add and remove, and doesn't call it a fault.
- **?** it couldn't be checked, or hasn't been since the last change.

How the checks work:

- **Home** is ✓ when the served serial is the one in the database, or later. This stands in for the "Loaded" check, which isn't built yet. Without it, a change that BIND refused would look fine, because every provider would match the old serial.
- **A provider that answers without the zone** is ✗, and one that doesn't answer is ?. A provider with no nameserver addresses is ?.
- **The registrar's nameservers** are the ones the parent zone lists. A resolver is used only to find the parent's servers. It can't be asked for the list itself, because it can return the zone's own NS records, which would match even when the registrar is out of date. For the same reason, a parent server that also serves the zone, and so answers from it, gives ?.
- **Home BIND's address** is the setting `Rivendell__HomeServer`.

An **ntfy** alert fires if any provider is stale for more than an hour, a reload is pending, or signatures have less than 7 days left. (Alerts about home itself being down come from galadriel, §3.3.)

### 4.9 Screens

- **Zones:** name, serial, status pills, DNSSEC badge; add zone; import.
- **Zone:** modelled on the FreeDNS page:
  - Options bar: *View zone file*, *Check* (named-checkzone output), *History* (snapshot list → view, diff, restore), *Providers* (tick which secondaries serve this zone), *DNSSEC*.
  - New record form with fields that change by type (MX/SRV priority; SRV weight, port and target; CAA flags, tag and value; and so on).
  - Records grouped by type with inline edit/delete via htmx, and a DDNS toggle on A/AAAA.
  - Status card: what the last check found about home, each provider address and the registrar (§4.8). The NS rows have no marks of their own, because a provider's names and addresses are separate lists.
  - NS rows read-only.
  - DNSSEC card: state, DS values with copy buttons, and parent check.
- **Providers:** NS names and addresses, transfer/notify IPs, TSIG key name, and **config snippets** (ACL, WireGuard `AllowedIPs`, nftables set) to paste where needed.
- **Import:** paste a zone file or AXFR output (e.g. copied from FreeDNS's *axfr* view). It is canonicalised with `named-compilezone`, parsed, previewed and saved ([#17](https://github.com/bfren/rivendell/issues/17)).
  - It only adds new zones. Only the serial is kept from the old SOA record, and the other settings are the usual ones for a new zone.
  - The preview shows what will be published, what was left out or changed, and what BIND said about the file. It includes the final check that publishing does (§4.6). Importing sends exactly what was previewed, which is then read and checked again.
  - A record that can't be read, or breaks a rule (§4.6), is shown as an error, and nothing can be saved until the pasted text is put right.
  - Text with `$INCLUDE` or `$GENERATE` in it is refused. The first makes BIND read other files on the server and show parts of them in its errors, and the second can make millions of records from one line.
- **Activity:** publishes, DDNS changes, status transitions.

How the pages work ([#16](https://github.com/bfren/rivendell/issues/16)):

- **Every response is a whole page.** Links and forms are plain HTML, and the layout tells htmx to fetch them and swap in only the `#main` element. So there are no fragments to keep in step with the pages.
- **A form is sent to the address that shows it.** If it is saved, the answer is a redirect to the next page. If it is refused, the answer is the same page with status 422, what was typed and what is wrong with it. Reloading then shows the form again.
- **One view renders every form**, from a list of fields that the handler builds.
- **The providers page** lists, adds and edits providers. It can't delete them yet, and the config snippets come in v1.2.
- **Restoring a version** ([#18](https://github.com/bfren/rivendell/issues/18)) asks first, then publishes the zone with that version's records and a new serial. Only the records come back, because a snapshot doesn't hold the SOA settings, default TTL or providers as data. If today's rules refuse a record, nothing changes and the page says which one and why.
- **Removing a zone** asks for a tick to say that the delegation has gone. The form doesn't use the registrar check (§4.8) yet.

### 4.10 Auth and request safety

- Caddy (LAN-only hostname, e.g. `rivendell.bfn.sh`) uses forward-auth to Authentik. The app listens only on loopback or a private Docker network, so the identity headers can't be forged from elsewhere.
- The app serves HTTP only, because Caddy handles HTTPS. `CreateSlimBuilder` leaves Kestrel's HTTPS support out, and adding it with `UseKestrelHttpsConfiguration()` makes the binary about a third bigger (10.8 MB to 14.6 MB). So a local `launchSettings.json`, which git ignores, must have only an `http://` address, or the app won't start ([#12](https://github.com/bfren/rivendell/pull/12)).
- Every state-changing request needs an antiforgery token (htmx sends it as a header). The keys that protect the tokens are kept in `keys`, beside the database, so a restart doesn't make open pages out of date. They are not encrypted, and ASP.NET logs a warning about that when it makes one: anyone who can read them can read the database too.
- Single user means no roles. The app simply refuses requests without the proxy identity header, `X-authentik-username` unless `Rivendell__UserHeader` names another. Caddy must remove that header from what browsers send. Only `/healthz` answers without it.
- Both checks run before routing to any page (`Guard`), so a new route can't be left out.
- In the Development environment only, `Rivendell__DevUser` stands in for the header, to run the app without the proxy.

### 4.11 Keeping the Merlin move cheap (v2)

v1 runs on ASP.NET, but these rules hold from the first commit:

1. **Handlers are plain functions** in `Rivendell.App`. They take a typed request and their dependencies and return `Task<Result<TViewModel>>` (or `Result<Redirect>`). No `HttpContext`, `IResult` or ASP.NET attributes appear outside `Rivendell.Web`.
2. **One route table as data:** method, template, name and handler, declared in one place. This mirrors Merlin's `Map(template, name?).Get/.Post` shape, so the v2 port is mechanical. Each entry's handler is a plain `RequestDelegate`, so ASP.NET's parameter binding (and its Request Delegate Generator) is never involved, which is AOT-safe by construction.
3. **No model binding.** The adapter parses form and route values explicitly into typed requests via `IParsable<T>` and small parse functions returning `Result`. This matches Merlin's strongly typed route parameters, and it's AOT-safe anyway. The fields of an editor form are the exception: the adapter passes their text on, and the handler in `Rivendell.App` parses it, because each problem has to go back beside its field with what was typed.
4. **Logic-free templates.** Views receive fully prepared view models (labels, CSS state, URLs already computed). Porting a view to Merlin's templating means rewriting markup, never logic.
5. **One error-mapping function** turns domain errors into HTTP responses (status + view). Merlin gets its own version of this one function.
6. **Background work** (publisher, status checks, DDNS) is plain `async` loops taking a `CancellationToken`, wrapped by a thin `IHostedService` in the adapter.

---

## 5. DDNS

### 5.1 Home IP (v1)

- **Detection.** Rivendell calls the echo endpoint on galadriel (§3.3) every 60 s. It goes over the normal internet path, not the tunnel: galadriel's public IP is deliberately not in `AllowedIPs`. Rivendell calls once forced to IPv4 and once to IPv6.
  - Alternative with no echo endpoint: `wg show wg-rivendell endpoints` on galadriel reports home's current public IPv4.
- **Debounce:** an address must be seen on two consecutive checks before it counts.
- **Update:** every record with `ddns = 'home'` gets the new address: A records for IPv4, AAAA for IPv6. A single publish request is queued per affected zone.
- **Restoring an earlier version** (§4.9) also brings back the home address of that time. So each check must compare every DDNS record with the home IP, and not only act when the IP changes.
- **TTL:** 300 s on DDNS records. End-to-end, a change usually reaches the providers within a minute, and resolvers within TTL + 1 minute.
- If IPv6 isn't available at home, AAAA DDNS records are left alone. They are not deleted.
- A home IP change doesn't affect publishing at all. The tunnel re-establishes from home (keepalive), and the providers only ever see galadriel's address.

### 5.2 Other clients (later, optional)

A dyndns2-compatible `/nic/update` endpoint, exposed only through galadriel and proxied over the tunnel to the app. Each record has its own token (stored hashed), with rate limiting. This would need an extra forwarding rule and a small reverse proxy on galadriel. The rest of the UI stays LAN-only.

---

## 6. DNSSEC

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
| SQLite DB | home volume | restic (already in place) |
| Rendered zone files / `zones.conf` | home volume | not needed (re-renderable from DB) |
| DNSSEC keys (`key-directory`) | **home only** | **restic to Storage Box: essential** |
| TSIG `hetzner-xfr` | home + Hetzner Console | password manager |
| `rndc` key | home (app + BIND) | regenerate if lost |
| WireGuard private keys | each host | regenerate if lost |

Generate TSIG and rndc keys with `tsig-keygen -a hmac-sha256 <name>`. Add `deploy/**/keys/` and `*.key` to `.gitignore`.

---

## 8. Failure modes

| Failure | What happens | Mitigation |
|---|---|---|
| Home down / broadband outage | No edits or DDNS. Providers keep serving the signed zone for up to 28 days (SOA expire); signatures stay valid ≥ 30 days. | Galadriel health check → ntfy |
| Home IP changes | Tunnel re-establishes; providers unaffected; DDNS republishes | §5 |
| Galadriel down | Providers can't refresh. They keep serving until expire; no updates reach them in the meantime | Monitoring; galadriel holds no state, so rebuild from `deploy/galadriel` |
| Bad data published | `named-checkzone` blocks syntax and integrity errors; semantic mistakes fixed via History → Restore | Snapshots on every publish |
| A provider stale or broken | Others keep answering; resolvers retry | Status pills + ntfy; remove its NS at the registrar if prolonged |
| Provider changes its transfer IPs | Its transfers are dropped by galadriel's firewall | Status shows it stale; update provider config, re-paste snippets |
| DNSSEC keys lost | Zone bogus until the DS is replaced | Back up `key-directory`; documented emergency procedure |
| DS at parent but zone unsigned | Zone bogus | Lifecycle state machine (§6.2) |
| Outage longer than 28 days | Secondaries stop answering (SERVFAIL); still not bogus, as signatures outlive expire | Raise expire (and the signature timers) if long absences are expected; 1984 failover master |

---

## 9. Migration (per domain)

Inventory first: for each domain, record its registrar, current DNS host, DNSSEC status, and anything currently updating DDNS records at the old host.

1. **DNSSEC elsewhere?** If the domain has a DS today, remove it at the registrar and wait for the parent TTL before going further.
2. **Import:** paste the current zone (e.g. from FreeDNS's *axfr* view) into Rivendell → preview → save. Start unsigned, with providers Hetzner + 1984.
3. **Hetzner secondary:** create it; Rivendell's status shows Hetzner in sync. Compare answers between the old host and Hetzner record by record (a "compare with live" check in the app).
4. **Registrar:** set NS to the **Hetzner names only**. Wait for the old delegation to age out (parent NS TTL plus the old host's NS TTL, often 1 day).
5. **1984:** if the zone is currently a FreeDNS *primary*, delete it and add it back as a **slave** of galadriel. Do this **only after step 4**. FreeDNS warns that a deleted zone still delegated to its nameservers can be claimed by any other FreeDNS user.
6. **Registrar:** NS = Hetzner + 1984. Check the status pills.
7. **DDNS:** retire whatever updates the old host and flag those records `ddns = 'home'`.
8. **DNSSEC:** after a week of stable running, follow §6.2.

---

## 10. Delivery

### v1 (as soon as possible): enough to move domains off their current host

- **Phase 0, plumbing:** relay container on galadriel, WireGuard, home BIND on `10.99.0.2:5353`, a hand-written test zone on a spare domain, Hetzner + 1984 pulling through galadriel, galadriel health check → ntfy, simulated home outage. Answers every §12 item except the DNSSEC ones.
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

ntfy alerts from the app (provider stale, pending reload, signature expiry); snapshot diff view; provider config-snippets page; Activity page.

### v2: Merlin and Sassy

- Swap `Rivendell.Web` for a Merlin adapter (§4.11).
- Port the views to Merlin's templating.
- Restyle with Sassy in place of Tabler.

### Later (each optional)

Hetzner Cloud API provisioning; editing TLSA, SSHFP, HTTPS and delegation NS/DS; templates (Microsoft 365, …); dyndns2 endpoint for other clients.

---

## 11. Decisions

### Made

| Decision | Choice |
|---|---|
| Host | ASP.NET Core minimal APIs for v1; **Merlin in v2** |
| CSS | Tabler for v1; **Sassy in v2** |
| AOT | Native AOT from day one |
| Templates | RazorSlices (v1), logic-free |
| Interactivity | htmx 4 |
| Data access | Microsoft.Data.Sqlite + hand-written mapping |
| DNS checks | `dig` |
| Signing | At home (§6) |
| Relay | galadriel, single container, no DNS software (§3.3) |

### Still open (none blocks starting)

1. **Home host:** which machine runs Rivendell + BIND (arm64 if a Pi).
2. **Tunnel subnet:** a dedicated WireGuard interface (recommended).
3. **BIND image:** ISC's official image or a bfren BIND image (alpine-s6).
4. **Hetzner provisioning:** manual in the Console for now; API later.

---

## 12. Verify before relying

Phase 0 must confirm each of these.

- [ ] Hetzner secondary zones: exact NS names to publish and the **source IPs of their SOA/AXFR queries** (the docs list secondary NS addresses, but not explicitly as transfer sources).
- [ ] Hetzner accepts NOTIFY arriving from galadriel's IP (masqueraded), keyed with TSIG.
- [ ] Hetzner serves a **pre-signed** zone correctly (DNSKEY, RRSIG, NSEC intact).
- [ ] 1984 slave zones: which NS names serve them; source IPs of their transfers; whether they react to NOTIFY, and at which IP; TSIG support; pre-signed DNSSEC served correctly.
- [ ] BIND 9.20 accepts the `rivendell` policy values (`signatures-refresh P30D` with `signatures-validity P60D`) and `inline-signing yes` with `dnssec-policy none`; policy changes via re-rendered config + `rndc reconfig` behave as expected. *`named-checkconf` 9.20.30 accepts the configuration (19 December 2026); the behaviour is still to be tested.*
- [ ] BIND: `also-notify { <ip> key "<name>"; }` syntax (*accepted by `named-checkconf` 9.20.30, 19 December 2026*); `notify-source 10.99.0.2` with the tunnel route.
- [ ] `rndc zonestatus` output fields for inline-signed zones (unsigned vs signed serial).
- [x] `named-checkzone` flags that restrict integrity checks to in-zone data (no network). *`-i local`. The default, `full`, looks up the targets of MX, SRV and NS records outside the zone. Confirmed 19 December 2026 with BIND 9.20.30, and tested in `Tests.Rivendell.Bind`.*
- [ ] If run on the host instead of the relay container: nftables rules coexist with Docker's.
- [ ] Relay container: provider source IPs survive Docker's port publishing (iptables DNAT, not the userland proxy), so the `@secondaries` filter works inside the container.
- [x] AOT spike, linux-musl-x64: a `CreateSlimBuilder` app with one RazorSlice, Microsoft.Data.Sqlite and Pure.DI publishes with zero AOT warnings, and the SQLite native library loads on Alpine. *Confirmed 19 December 2026 with `scripts/aot-check.ps1` (.NET 11.0.1, SQLite 3.53.4, dig 9.20.30). Needed Wrap 3.0 (§4.1).*
- [x] AOT spike, linux-musl-arm64: the same check, run on an arm64 machine. *Confirmed 19 December 2026 with `scripts/aot-check.ps1 -Platform linux/arm64`, on an arm64 Mac with Colima (SQLite 3.53.4, dig 9.20.30). Nothing needed fixing.*
- [x] htmx 4: how it sends the antiforgery token header and handles non-2xx responses (validation errors rendered into the form). *`hx-headers:inherited` on the body adds it to every request: without `:inherited`, htmx 4 doesn't pass attributes down. It swaps in every response except 204 and 304, whatever the status, so a 422 needs no setting. Confirmed 19 December 2026 with htmx 4.0.2 in Edge, against the AOT build.*
- [ ] 1984 serves a 60 s TTL unchanged on a slave zone (its own editor's lowest choice is 120).
- [ ] Namecheap: DNSSEC available for each TLD in use.
- [ ] ISC container image name and tags, including arm64.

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

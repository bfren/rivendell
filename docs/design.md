# Rivendell — design

This has only what no single file can say: the shape of the whole, why it is safe, and what was left out. How something works is in the code, and the reason for a detail is in a comment beside it. Plans are [issues](https://github.com/bfren/rivendell/issues).

Rivendell is a small, self-hosted web interface for managing authoritative DNS zones. The zones live on a **hidden primary** BIND server on the home network. They are served to the world only by external secondary providers, such as Hetzner and Hurricane Electric. Those reach home through a public relay that forwards packets and holds no DNS data of its own. The relay runs on any machine with a public IPv4 address, called **the remote** here.

Like the Hidden Valley, the source of truth is never visible from outside. Only its messengers are.

## Scope

It is for one user, behind the proxy's login. v1 follows once a real domain has run on it for a week and Wrap 3.0.0 is out ([#2](https://github.com/bfren/rivendell/issues/2)).

It won't have:

- URL redirects.
- Accounts, permissions for each zone, or moving zones between users.
- Zones that it copies from someone else's primary.
- deSEC as a provider. It doesn't act as a secondary for a customer's primary, and it signs zones itself.

## Architecture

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
                                      │ for BIND, and to ask for home's address
                                      ▼
                remote (public IPv4) — no DNS software
                nftables: provider IPs → :53  ⇒  DNAT to 10.18.7.2:5353
                          home → providers    ⇒  masquerade as the remote
                health check → ntfy if home stops answering
                                      │
                     ┌────────────────┴────────────────┐
                     ▼                                 ▼
              Hetzner DNS secondary              Hurricane Electric
              primary = remote IP, TSIG          primary = remote IP, TSIG
                     └──────────── NS at registrar ────┘
                                (Namecheap, + DS)
```

BIND is set up to sign, but no zone is signed yet, because the app can't turn it on ([#122](https://github.com/bfren/rivendell/issues/122)). What this page says about signatures, DNSSEC keys and DS records is for when it can.

The providers believe that their primary is the remote. Every packet they send there is passed down the tunnel, and **home BIND answers it**. If home is off, they get no reply, as with a router that forwards a port to a server that is switched off.

| Decision | Reason |
|---|---|
| Hidden primary and signer at home | One source of truth, with DNSSEC keys that never leave the house. |
| The remote forwards packets, and isn't a DNS server | It gives the providers a stable public address and hides home's, which may change, without exposing home or holding any state. |
| No cache or copy on the remote | The secondaries are the cache. One that answered their SOA checks would reset their expire timers and keep them serving for ever, even after signatures lapse. |
| The database is the source of truth, and zone files are rendered from it | This gives history, restoring and validation before anything reaches BIND. It avoids the journal and freeze/thaw that dynamic zones need. |
| Only IPv4 between the providers and home | One address family keeps the firewall rules simple. The providers still serve the zones over both. |

## Security

**The remote is the machine most likely to be taken over,** because it is public. Whoever controls it holds its tunnel key, and can forge the providers' addresses inside the tunnel. So:

- **The tunnel reaches nothing at home but BIND, on port 5353.** WireGuard, BIND and the app share one container network of their own, with a firewall, and nothing is published on the home host. The app listens in the same network, so the firewall is needed even so.
- **A provider uses a TSIG key if it can.** With one, the remote can only delay or drop traffic. Without one, it could copy a zone, or send the provider a false one and so change any record. Few providers support TSIG, so one that doesn't can be let in by its address alone, and Rivendell warns about it ([#215](https://github.com/bfren/rivendell/issues/215)).
- **A key belongs to one zone at one provider,** so a secret that leaks affects only that. The app makes the keys, and keeps them in the database, so that one transaction covers a zone and its key ([#69](https://github.com/bfren/rivendell/issues/69)). The rndc, WireGuard and DNSSEC keys are never in it.
- **The remote decides which address DDNS publishes,** because home asks it, inside the tunnel. It could send visitors elsewhere, but [CAA records](../deploy/README.md#certificates-for-ddns-names) stop it getting certificates for those names.

**The relay can be used to send home's answers to a provider,** by forging the provider's address. Its limit of 20 UDP packets a second is what bounds that, at about 200 kbit/s for all providers together, and this is accepted ([#151](https://github.com/bfren/rivendell/issues/151)).

**The app trusts the user name that the proxy sends, but only with a secret that the two share.** The firewall can't tell the proxy from anything else on its Docker network or on the home host, so a user name alone proves nothing ([#150](https://github.com/bfren/rivendell/issues/150)). The proxy must still replace the user name in what a browser sends, and nothing else should join that network.

## When something fails

| Failure | What happens | What to do |
|---|---|---|
| Home is down | No changes or DDNS. The providers go on serving for up to 28 days (SOA expire). | The relay sends an alert, if it has been told where to |
| Home's address changes | The tunnel starts again from home, and DDNS publishes the new address. The providers notice nothing. | Nothing |
| The remote is down | As for home being down | It holds no state, so set it up again |
| The remote is taken over | Updates can be stopped, and the address of DDNS records chosen. At a provider without TSIG, zones can be copied and any record changed. Nothing else (see above). | Set it up again with new WireGuard keys, and check the DDNS records and what providers without TSIG serve |
| Bad data is published | BIND's checker stops mistakes in syntax, but not in meaning | Restore an earlier version from History |
| A provider is out of date or down | The others answer. Rivendell sends an alert if one is out of date, or a nameserver of one hasn't answered, for 4 hours | If it lasts, remove its nameservers at the registrar |
| A provider changes the addresses it transfers from | The remote drops its transfers, and Rivendell sends an alert that it is out of date | Change the provider in Rivendell, then do what its status page says to on the remote |

## What was left out

| Left out | Reason |
|---|---|
| ASP.NET Core minimal APIs and RazorSlices | Replaced by Merlin, so that it is tried in a real app before its 1.0 ([#47](https://github.com/bfren/rivendell/issues/47)) |
| Dapper and EF | Native AOT, and there are few tables |
| Pure.DI | It put its whole API, with 250 broken doc links, into our assembly for very little wiring ([#20](https://github.com/bfren/rivendell/issues/20)) |
| DryIoc | It gives trim and AOT warnings ([#20](https://github.com/bfren/rivendell/issues/20)) |
| HTTPS in the app | Caddy handles it, and Kestrel's support makes the binary about a third bigger ([#12](https://github.com/bfren/rivendell/pull/12)) |
| `bfren/aspnet` for the live image | It has a .NET runtime, which a Native AOT binary doesn't use ([#22](https://github.com/bfren/rivendell/issues/22)) |
| ISC's BIND image | It has no arm64 version, which home needs ([#36](https://github.com/bfren/rivendell/issues/36)) |
| `bfren/wireguard` | It is a server that writes its own configuration, and has no nftables ([#36](https://github.com/bfren/rivendell/issues/36)) |
| Running the relay without a container | The host's other services and Docker's rules would need a wider and more fragile firewall ([#34](https://github.com/bfren/rivendell/issues/34)) |
| DDNS for IPv6 | No AAAA record needs it, and it would take a helper on the home host, because neither the relay nor the app can see home's IPv6 address ([#265](https://github.com/bfren/rivendell/issues/265)) |
| A log out button | The login is the proxy's, and a browser can't reliably be made to forget a password ([#72](https://github.com/bfren/rivendell/issues/72)) |
| An edit mode that publishes several changes at once | Forgetting to publish would leave someone believing that a change is live. History shows edits made close together as one row instead ([#269](https://github.com/bfren/rivendell/issues/269)) |
| A setting for where backups go | `./rv`, Docker Compose and the app each read it in their own way, which caused most of the bugs that the reviews found. Backups are always in `v/backup` ([#239](https://github.com/bfren/rivendell/pull/239)) |

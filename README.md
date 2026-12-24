# <picture><img src="docs/logo/logo-light.svg" alt="Rivendell" height="64"></picture>

A small, self-hosted web interface for managing authoritative DNS zones on a hidden-primary BIND server,
published to external secondary providers. See [docs/design.md](docs/design.md).

## Deploy

Follow the steps in [deploy/README.md](deploy/README.md).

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

   From 0.6.0 or earlier, Rivendell then says "You're not logged in" until you have
   [given your proxy its secret](deploy/README.md#the-proxys-secret).
3. **Remote, terminal:** `./rv check example.com`, with one of your domains. It must say
   `home answers for example.com`.

Your providers go on answering for your domains meanwhile. See also
[what an upgrade replaces](deploy/README.md#what-it-replaces) and [how to go back](deploy/README.md#going-back).

## Layout

| Project | Role |
|---|---|
| `Rivendell.Domain` | Pure: types, parsing, validation, rendering, serials |
| `Rivendell.Bind` | Effects: zone files, `named-checkzone`, `named-compilezone`, `named-checkconf`, `rndc`, `dig` |
| `Rivendell.Data` | Effects: SQLite |
| `Rivendell.App` | Host-agnostic handlers, view models, the background publisher and status checks, composition |
| `Rivendell.Web` | [Merlin](https://github.com/bfren/merlin) adapter: route table, reading requests, `Result` → reply, templates |

## Build and test

Requires the .NET 11 SDK. Open `rivendell.code-workspace` in VS Code, or `Rivendell.slnx` in Visual Studio.

```pwsh
dotnet build Rivendell.slnx
dotnet test --solution Rivendell.slnx
```

`Tests.Rivendell.Bind` runs real BIND in a container. Without Docker those tests are skipped, except in CI, where they
fail. On Windows without Docker Desktop, they use the Docker engine in the default WSL distribution.

## Run it

Requires the .NET 11 SDK, Docker and PowerShell 7. On Windows without Docker Desktop, the script uses the Docker engine
in the default WSL distribution.

```pwsh
./scripts/run.ps1
```

This publishes the app and runs it at <http://127.0.0.1:8099>, in a container that has BIND's tools. Leave it running,
and after a change run the script again in another terminal: it publishes the app and restarts it, in a few seconds.
The data is kept between runs, in the Docker volumes `rivendell-dev-data` and `rivendell-dev-bind`.

No BIND server runs beside the app, so every change stays "BIND has not been told yet" and the status of Home is "?".
There is no relay either, so DDNS records aren't updated, and the log says so every minute. The status page shows
the tunnel as not working, and BIND as "?" because there is no key to ask it with.
It is a normal build, not Native AOT, so run the [AOT check](#aot-check) before merging.

`dotnet run` is enough to look at the pages, but saving or importing a zone needs BIND's tools, which Windows doesn't
have. Don't run it in WSL from a checkout that Windows also builds: they share `obj/`, and the build
fails. The app has no HTTPS, so a `launchSettings.json` of your own must have only an `http://` address.

The app refuses every request that doesn't come through the proxy, with a user's name in one header and the proxy's
secret in `X-Rivendell-Secret`. To run it without the proxy, set `Rivendell__DevUser` to any name, as the script does.
This works only when `ASPNETCORE_ENVIRONMENT` is `Development`, which is also the only one that starts without a secret.

| Setting | Default | What it is |
|---|---|---|
| `Rivendell__Database` | `rivendell.db` | The database |
| `Rivendell__BindDirectory` | `bind` | The folder shared with BIND |
| `Rivendell__HomeServer` | `10.18.7.2:5353` | Where home BIND answers DNS queries, as an address and port, for the status checks |
| `Rivendell__Relay` | `http://10.18.7.1:8080` | Where the relay says which address home has, inside the tunnel, for DDNS |
| `Rivendell__PrimaryAddress` | none | The remote's public IPv4 address, which the names of keys for Hetzner have in them |
| `Rivendell__KeysDirectory` | `/etc/bind/keys` | Where keys made before Rivendell made them itself are read from when it starts |
| `Rivendell__NtfyUrl` | none | The [ntfy](https://ntfy.sh) topic to send alerts to, which must be `https`. Without it, none are sent |
| `Rivendell__NtfyToken` | none | The token for that topic, which it needs |
| `Rivendell__NtfyAllowHttp` | off | `true` lets the topic be `http`, for an ntfy on your own network. The token then goes unencrypted with every alert |
| `Rivendell__BindAlertAfter` | `00:10:00` | How long BIND can be behind before an alert is sent |
| `Rivendell__UserHeader` | `X-authentik-username` | The header the proxy puts the user's name in |
| `Rivendell__ProxySecret` | none | What the proxy sends in `X-Rivendell-Secret`, of at least 32 characters. Without it, no user name is believed |

## AOT check

Requires the .NET 11 SDK, Docker and PowerShell 7. On Windows without Docker Desktop, the script uses the Docker
engine in the default WSL distribution.

```pwsh
./scripts/aot-check.ps1
```

This runs the tests, builds the live image with Native AOT, and tests the app in it. Any AOT or trim warning fails the
build. GitHub runs it on every pull request.

## Deploy check

```pwsh
./scripts/deploy-check.ps1
```

This runs both ends of the tunnel from the files in `deploy/`, with a pretend provider, and tests them. Docker must be
able to run privileged containers. `-NoBuild` uses the images that are already there.

GitHub runs it on a pull request that changes `deploy/`, `overlay/`, `Dockerfile`, `.dockerignore`, `Version` or the
script, and on `main` when `src/` or `Directory.Packages.props` changes too, unless a pull request's check has passed on
the same files. It isn't a required check, so look at its result before merging.

## Vendored front-end files

Pinned copies in `src/Rivendell.Web/wwwroot/lib/`, unmodified. From npm packages:

| File | npm package | Version | Licence |
|---|---|---|---|
| `tabler/tabler.min.css` | `@tabler/core` | 1.8.5 | MIT |
| `tabler/tabler.min.js` | `@tabler/core` | 1.8.5 | MIT |
| `htmx/htmx.min.js` | `htmx.org` | 4.0.2 | 0BSD |
| `bootstrap-icons/bootstrap-icons.svg` | `bootstrap-icons` | 1.13.2 | MIT |

htmx 4 is on npm's `next` tag; `latest` is still htmx 2.

Fonts, from GitHub:

| File | Repository | Version | Licence |
|---|---|---|---|
| `inter/InterVariable.woff2` | [rsms/inter](https://github.com/rsms/inter) | 4.1 | OFL-1.1 |
| `outfit/Outfit-SemiBold.woff2` | [Outfitio/Outfit-Fonts](https://github.com/Outfitio/Outfit-Fonts) | commit `9027738` | OFL-1.1 |

Google Fonts' copy of Inter won't do: it leaves out the letters that tell I from l.
